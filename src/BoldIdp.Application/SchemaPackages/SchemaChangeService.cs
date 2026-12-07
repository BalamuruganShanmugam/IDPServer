using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BoldIdp.Application.SchemaPackages;

public sealed record SchemaFieldChangeDto(string Kind, string Path, string? NewPath, string? OldType, string? NewType, string Text);

public sealed record DestinationImpact(Guid Id, string Name, string Type, bool Enabled, IReadOnlyList<string> Notes);

/// <summary>Documents of the schema waiting for review or being reviewed: they are processed again after the change.</summary>
public sealed record ReprocessImpact(int UnderReview, int WithSavedEdits, int OpenNow);

/// <summary>What saving a schema change does, shown before the person confirms.</summary>
/// <param name="Rules">What happens to the schema's business rules: renamed fields are renamed in them, rules using removed fields are removed.</param>
public sealed record SchemaChangeImpact(
    string SchemaName,
    IReadOnlyList<SchemaFieldChangeDto> Changes,
    IReadOnlyList<DestinationImpact> Destinations,
    ReprocessImpact Documents,
    bool Reprocesses,
    IReadOnlyList<string>? Rules = null);

/// <summary>
/// What disabling or deleting a package touches. Documents already on its schema finish with its last definition (review, delivery,
/// Export Data); <paramref name="ReplacedBy"/> names another enabled package with the same schema name, whose definition they use instead.
/// </summary>
public sealed record PackageUsage(string SchemaName, int UnderReview, int OpenNow, int Processing, string? ReplacedBy);

public sealed record SchemaChangeOutcome(int DestinationsUpdated, int DocumentsReprocessing);

/// <summary>A document being processed again; <paramref name="Reason"/> is "Schema changed", "Reprocessed manually" or "Re-extracted manually".</summary>
public sealed record ReprocessingDocument(Guid DocumentId, string FileName, string? SchemaName, string Status, string Stage, int Progress, DateTime QueuedAt, string? Reason = null);

/// <summary>
/// Applies a saved schema change across the application. Field changes (added, removed, renamed or retyped fields) update the field
/// mappings of every destination and send the schema's documents that are waiting for review, or being reviewed, back for processing
/// against the new schema. Approved documents are not touched. Rules, keywords and descriptions are not field changes.
/// </summary>
public sealed class SchemaChangeService
{
    // Saved destinations live under the integrations tenant; reviews under the document tenant.
    private static readonly Guid DestinationTenant = new("00000000-0000-0000-0000-000000000001");

    private readonly ISchemaPackageRepository _packages;
    private readonly IIntegrationDestinationRepository _destinations;
    private readonly IReviewRepository _reviews;
    private readonly ReviewLockService _locks;
    private readonly ReviewEventDrain _drain;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly TimeProvider _time;
    private readonly ILogger<SchemaChangeService> _logger;

    public SchemaChangeService(ISchemaPackageRepository packages, IIntegrationDestinationRepository destinations, IReviewRepository reviews,
        ReviewLockService locks, ReviewEventDrain drain, BoldIdp.Domain.IDocumentRepository documents, TimeProvider? time = null, ILogger<SchemaChangeService>? logger = null)
    {
        _packages = packages;
        _destinations = destinations;
        _reviews = reviews;
        _locks = locks;
        _drain = drain;
        _documents = documents;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<SchemaChangeService>.Instance;
    }

    private static Guid ReviewTenant => TenantGuard.EnsureTenant((Guid?)null);

    public static SchemaFieldChangeDto ToDto(SchemaFieldChange c) => new(c.Kind.ToString(), c.Path, c.NewPath, c.OldType, c.NewType, c.Describe());

    /// <summary>Null when the package is unknown.</summary>
    public async Task<SchemaChangeImpact?> PreviewAsync(string packageId, SchemaDefinition candidate, IReadOnlyCollection<string> notRenamed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var record = await _packages.GetAsync(new PackageId(packageId), ct);
        if (record is null) return null;
        var schemaName = record.Package.SchemaName;
        var changes = SchemaChangeAnalyzer.FindChanges(record.Package.Schema, candidate, notRenamed);

        var destinations = new List<DestinationImpact>();
        if (changes.Count > 0)
        {
            foreach (var d in await _destinations.GetAllByTenantAsync(DestinationTenant, ct))
            {
                var result = DestinationSchemaReconciler.Reconcile(d.DestinationType, d.ConfigurationJson, schemaName, changes);
                if (result.Notes.Count > 0) destinations.Add(new DestinationImpact(d.Id, d.Name, d.DestinationType.ToString(), d.IsEnabled, result.Notes));
            }
        }

        var active = changes.Count > 0 ? await ActiveReviewsAsync(schemaName, ct) : [];
        var now = _time.GetUtcNow().UtcDateTime;
        var documents = new ReprocessImpact(active.Count, active.Count(r => r.DraftData is not null), active.Count(r => r.Lock is { } l && !l.IsExpired(now)));
        var (_, ruleNotes) = PackageFieldReferences.ReconcileRules(candidate.Rules, changes);
        return new SchemaChangeImpact(schemaName, changes.Select(ToDto).ToList(), destinations, documents, changes.Count > 0, ruleNotes);
    }

    /// <summary>Documents that use the package's schema now, shown before it is disabled or deleted. Null when the package is unknown.</summary>
    public async Task<PackageUsage?> UsageAsync(string packageId, CancellationToken ct)
    {
        var record = await _packages.GetAsync(new PackageId(packageId), ct);
        if (record is null) return null;
        var schemaName = record.Package.SchemaName;
        var active = await ActiveReviewsAsync(schemaName, ct);
        var now = _time.GetUtcNow().UtcDateTime;
        var processing = (await _documents.GetAllAsync(ct))
            .Count(d => d.Status is BoldIdp.Domain.DocumentStatus.Processing && Same(d.SchemaName, schemaName));
        var replacedBy = (await _packages.ListAsync(false, ct))
            .FirstOrDefault(r => r.Package.Enabled && r.Package.PackageId != record.Package.PackageId && Same(r.Package.SchemaName, schemaName))?.Package.PackageId.Value;
        return new PackageUsage(schemaName, active.Count, active.Count(r => r.Lock is { } l && !l.IsExpired(now)), processing, replacedBy);
    }

    /// <summary>Runs after the schema was saved. A destination or review that fails is logged and skipped; the others still update.</summary>
    public async Task<SchemaChangeOutcome> ApplyAsync(string schemaName, IReadOnlyList<SchemaFieldChange> changes, string? fromVersion, string? toVersion, CancellationToken ct)
    {
        if (changes.Count == 0) return new SchemaChangeOutcome(0, 0);

        var updated = 0;
        foreach (var d in await _destinations.GetAllByTenantAsync(DestinationTenant, ct))
        {
            var result = DestinationSchemaReconciler.Reconcile(d.DestinationType, d.ConfigurationJson, schemaName, changes);
            if (!result.Changed) continue;
            try
            {
                d.ConfigurationJson = result.ConfigJson;
                d.UpdatedAtUtc = _time.GetUtcNow();
                await _destinations.UpdateAsync(d, ct);
                updated++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Schema change: destination {DestinationId} could not be updated for schema {Schema}.", d.Id, schemaName);
            }
        }

        var notes = $"The {schemaName} schema changed{(fromVersion is null || toVersion is null ? string.Empty : $" (v{fromVersion} to v{toVersion})")}: " +
                    string.Join("; ", changes.Select(c => c.Describe())) + ". The document is processed again against the new schema.";
        if (notes.Length > 2000) notes = notes[..1997] + "...";
        var reprocessing = 0;
        foreach (var review in await ActiveReviewsAsync(schemaName, ct))
        {
            try
            {
                var closed = await _locks.RunExclusiveAsync(review.TenantId, review.Id, async (current, now) =>
                {
                    if (current.ReviewStatus is not (ReviewStatus.NeedsReview or ReviewStatus.InReview)) return false;
                    current.CloseForSchemaChange(notes, now);
                    await _reviews.UpdateAsync(current, ct);
                    // Publishes ReviewSuperseded: the document goes back to Processing and the review consumer queues the processing job.
                    await _drain.DrainAsync(current, BoldIdp.SharedKernel.CorrelationContext.Current is { Length: > 0 } c ? c : Guid.NewGuid().ToString("N"), ct);
                    return true;
                }, ct);
                if (closed) reprocessing++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Schema change: review {ReviewId} could not be sent back for processing.", review.Id);
            }
        }

        _logger.LogInformation("Schema {Schema} changed: {Destinations} destination(s) updated, {Documents} document(s) sent back for processing.", schemaName, updated, reprocessing);
        return new SchemaChangeOutcome(updated, reprocessing);
    }

    /// <summary>
    /// Documents sent back for processing that have not finished yet, whatever sent them back: a schema change or a manual reprocess
    /// (from review, failed or rejected). A document counts from its "Reprocessing Requested" entry until processing completes or fails.
    /// Optionally for one schema.
    /// </summary>
    public async Task<IReadOnlyList<ReprocessingDocument>> ReprocessingAsync(string? schemaName, CancellationToken ct)
    {
        var result = new List<ReprocessingDocument>();
        foreach (var document in await _documents.GetAllAsync(ct))
        {
            if (document.Status is not (BoldIdp.Domain.DocumentStatus.Processing or BoldIdp.Domain.DocumentStatus.Uploaded)) continue;
            if (PendingReprocess(document) is not { } request) continue;
            if (schemaName is not null && !Same(document.SchemaName, schemaName)) continue;
            result.Add(new ReprocessingDocument(document.Id, document.DisplayFileName, document.SchemaName, document.Status.ToString(), document.CurrentStage.ToString(),
                document.Status == BoldIdp.Domain.DocumentStatus.Processing ? document.Progress : 0, request.CreatedAtUtc.UtcDateTime,
                request.Metadata.TryGetValue("reason", out var reason) ? reason : null));
        }

        return result.OrderBy(d => d.QueuedAt).ToList();
    }

    /// <summary>The latest "Reprocessing Requested" entry when no processing has completed or failed since; otherwise null.</summary>
    public static BoldIdp.Domain.AuditEntry? PendingReprocess(BoldIdp.Domain.DocumentContext document)
    {
        var trail = document.AuditTrail.ToList();
        var index = trail.FindLastIndex(a => a.Action.StartsWith(BoldIdp.Domain.HistoryEventTypes.ReprocessRequested, StringComparison.Ordinal));
        if (index < 0) return null;
        var finished = trail.Skip(index + 1).Any(a => a.Action.StartsWith(BoldIdp.Domain.HistoryEventTypes.ProcessingCompleted, StringComparison.Ordinal)
            || a.Action.StartsWith(BoldIdp.Domain.HistoryEventTypes.ProcessingFailed, StringComparison.Ordinal));
        return finished ? null : trail[index];
    }

    /// <summary>
    /// Open reviews of the schema in every tenant that has documents on it. Schema packages are shared by all tenants, but reviews are
    /// stored under their document's tenant, so looking only in the default tenant missed the reviews of signed-in tenants: their
    /// documents were never reprocessed after a schema change and stayed "Review Required".
    /// </summary>
    private async Task<List<Review>> ActiveReviewsAsync(string schemaName, CancellationToken ct)
    {
        var tenants = new HashSet<Guid> { ReviewTenant };
        foreach (var document in await _documents.GetAllAsync(ct))
        {
            if (Same(document.SchemaName, schemaName)) tenants.Add(TenantGuard.EnsureTenant(document.TenantId));
        }

        var result = new List<Review>();
        foreach (var tenant in tenants)
        {
            result.AddRange((await _reviews.ListAsync(tenant, null, ct))
                .Where(r => r.ReviewStatus is ReviewStatus.NeedsReview or ReviewStatus.InReview && Same(r.SchemaName, schemaName)));
        }

        return result.GroupBy(r => r.Id).Select(g => g.First()).ToList();
    }

    private static bool Same(string? a, string? b) =>
        a is not null && b is not null && Normalize(a) == Normalize(b);

    private static string Normalize(string v) => new string(v.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}
