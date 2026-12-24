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

/// <param name="ColumnRenames">Database columns that can be renamed with their field, when the person confirms it for this destination.</param>
public sealed record DestinationImpact(Guid Id, string Name, string Type, bool Enabled, IReadOnlyList<string> Notes,
    IReadOnlyList<ColumnRename>? ColumnRenames = null);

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

/// <param name="ColumnRenamesFailed">Destinations whose confirmed column renames could not be made; they keep the old columns.</param>
public sealed record SchemaChangeOutcome(int DestinationsUpdated, int DocumentsReprocessing, int ColumnRenamesFailed = 0);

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
    private readonly IExportJobRepository? _exports;
    private readonly DestinationOperationsService? _operations;
    private readonly ILogger<SchemaChangeService> _logger;

    public SchemaChangeService(ISchemaPackageRepository packages, IIntegrationDestinationRepository destinations, IReviewRepository reviews,
        ReviewLockService locks, ReviewEventDrain drain, BoldIdp.Domain.IDocumentRepository documents, TimeProvider? time = null, ILogger<SchemaChangeService>? logger = null,
        IExportJobRepository? exports = null, DestinationOperationsService? operations = null)
    {
        _exports = exports;
        _operations = operations;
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
    public async Task<SchemaChangeImpact?> PreviewAsync(string packageId, SchemaDefinition candidate, IReadOnlyCollection<string> notRenamed, CancellationToken ct, bool mayRenameColumns = false)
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
                var settings = WithLineItemTables(d, schemaName, changes, candidate).ConfigJson;
                var offers = await ColumnRenamesAsync(d, schemaName, changes, ct, settings);
                var result = DestinationSchemaReconciler.Reconcile(d.DestinationType, settings, schemaName, changes, offers.NewColumns);
                if (result.Notes.Count == 0) continue;
                destinations.Add(new DestinationImpact(d.Id, d.Name, d.DestinationType.ToString(), d.IsEnabled, offers.Problem is null ? result.Notes : [.. result.Notes, offers.Problem],
                    mayRenameColumns ? offers.Renames : []));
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

    /// <summary>The columns that can be renamed with their fields, and why the tables could not be read when that failed.</summary>
    /// <param name="NewColumns">Columns of tables that do not exist yet: Bold IDP creates them with the new name, so nothing is asked.</param>
    public sealed record ColumnRenameOffer(IReadOnlyList<ColumnRename> Renames, string? Problem, IReadOnlyList<ColumnRename> NewColumns);

    /// <summary>
    /// The columns of one database destination that can be renamed with their fields: only in tables Bold IDP manages, only a column that
    /// is there under the old name, and only when the new name is free. Every other table is left alone.
    /// </summary>
    /// <param name="settings">The destination's settings with its line-item tables written down, when they differ from the saved ones.</param>
    public async Task<ColumnRenameOffer> ColumnRenamesAsync(IntegrationDestination destination, string schemaName, IReadOnlyList<SchemaFieldChange> changes, CancellationToken ct, string? settings = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        settings ??= destination.ConfigurationJson;
        if (_operations is null || destination.DestinationType != IntegrationDestinationType.SqlDatabase) return new ColumnRenameOffer([], null, []);
        var candidates = DestinationSchemaReconciler.Reconcile(destination.DestinationType, settings, schemaName, changes).ColumnRenames ?? [];
        if (candidates.Count == 0) return new ColumnRenameOffer([], null, []);
        try
        {
            var state = await _operations.InspectAsync(DestinationTenant, settings, schemaName, ct);
            var all = state.Children.Values.Append(state.Main).ToList();
            var tables = all.Where(t => t.Exists && t.Managed).ToList();
            bool Missing(string table) => all.Any(t => t.Table.Equals(table, StringComparison.OrdinalIgnoreCase) && !t.Exists);
            bool OnlyOne(ColumnRename r) => candidates.Count(o => o.Table.Equals(r.Table, StringComparison.OrdinalIgnoreCase) && o.To.Equals(r.To, StringComparison.OrdinalIgnoreCase)) == 1;
            bool Has(string table, string column) => tables.Any(t => t.Table.Equals(table, StringComparison.OrdinalIgnoreCase) && t.Columns.Any(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase)));
            return new ColumnRenameOffer(candidates.Where(r => Has(r.Table, r.From) && !Has(r.Table, r.To) && OnlyOne(r)).ToList(), null,
                candidates.Where(r => Missing(r.Table) && OnlyOne(r)).ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Schema change: the tables of destination {DestinationId} could not be read.", destination.Id);
            return new ColumnRenameOffer([], "The tables could not be read, so renamed fields keep their old columns.", []);
        }
    }

    private static (string ConfigJson, IReadOnlyDictionary<string, IReadOnlyList<string>> Added) WithLineItemTables(IntegrationDestination d, string schemaName, IReadOnlyList<SchemaFieldChange> changes, SchemaDefinition? schema) =>
        schema is null || d.DestinationType != IntegrationDestinationType.SqlDatabase
            ? (d.ConfigurationJson, new Dictionary<string, IReadOnlyList<string>>())
            : DestinationSchemaReconciler.WithLineItemTables(d.ConfigurationJson, schemaName, changes, DestinationOperationsService.TablesOf(schema));

    /// <summary>
    /// Renames the columns in <paramref name="renames"/>, points the destination's unfinished exports to them and to
    /// <paramref name="newColumns"/> (tables that do not exist yet) and saves the destination. When a step fails, the earlier ones are
    /// undone and false is returned: the destination then keeps its old columns.
    /// </summary>
    private async Task<bool> RenameColumnsAsync(IntegrationDestination d, string schemaName, IReadOnlyList<SchemaFieldChange> changes,
        IReadOnlyList<ColumnRename> renames, IReadOnlyList<ColumnRename> newColumns, CancellationToken ct)
    {
        var before = d.ConfigurationJson;
        var all = renames.Concat(newColumns).ToList();
        if (renames.Count > 0)
        {
            var renamed = await _operations!.ApplyDatabaseChangesAsync(DestinationTenant, before, renames.Select(r => new BoldIdp.Application.Abstractions.DatabaseSchemaChange("renameColumn", r.Table, r.From, r.To)).ToList(), ct);
            if (!renamed.Success)
            {
                _logger.LogWarning("Schema change: columns of destination {DestinationId} were not renamed: {Message}", d.Id, renamed.Message);
                return false;
            }
        }

        var undo = new List<(Guid Id, string Mapping)>();
        try
        {
            await SaveMissingAsync(d, schemaName, ct);
            foreach (var job in _exports is null ? [] : await _exports.UnfinishedAsync(d.Id.ToString(), ct))
            {
                if (!string.Equals(job.SchemaId, schemaName, StringComparison.OrdinalIgnoreCase) || job.MappingSnapshot is not { } saved) continue;
                undo.Add((job.Id, saved));
                await _exports!.ReplaceMappingAsync(job.Id, ExportMappingSnapshot.RenameColumns(saved, all), ct);
            }

            await SaveMappingAsync(d, schemaName, changes, all, ct);
            _logger.LogInformation("Audit: columns renamed for destination {DestinationId}: {Renames}", d.Id, string.Join("; ", all.Select(r => $"{r.Table}.{r.From} to {r.To}")));
            return true;
        }
        catch (Exception ex)
        {
            // Not cancellable: half a rename would send new rows to a second column.
            _logger.LogError(ex, "Schema change: destination {DestinationId} could not be saved after its columns were renamed; undoing the renames.", d.Id);
            d.ConfigurationJson = before;
            var back = renames.Count == 0 ? null : await _operations!.ApplyDatabaseChangesAsync(DestinationTenant, before, renames.Select(r => new BoldIdp.Application.Abstractions.DatabaseSchemaChange("renameColumn", r.Table, r.To, r.From)).ToList(), CancellationToken.None);
            if (back is { Success: false }) _logger.LogError("Schema change: the column renames of destination {DestinationId} could not be undone: {Message}", d.Id, back.Message);
            foreach (var (id, mapping) in undo) await _exports!.ReplaceMappingAsync(id, mapping, CancellationToken.None);
            if (ex is OperationCanceledException) throw;
            return false;
        }
    }

    // Exports created before 0001 have no mapping of their own yet: they keep the one that applied until now.
    private Task SaveMissingAsync(IntegrationDestination d, string schemaName, CancellationToken ct) => _exports is null
        ? Task.CompletedTask
        : _exports.SaveMissingMappingAsync(d.Id.ToString(), schemaName, ExportMappingSnapshot.Take(d.DestinationType, d.ConfigurationJson, schemaName), ct);

    /// <summary>Saves the destination's mapping after the schema change. True when saved or when nothing had to change.</summary>
    private async Task<bool> SaveMappingAsync(IntegrationDestination d, string schemaName, IReadOnlyList<SchemaFieldChange> changes, IReadOnlyList<ColumnRename> renamed, CancellationToken ct)
    {
        var result = DestinationSchemaReconciler.Reconcile(d.DestinationType, d.ConfigurationJson, schemaName, changes, renamed);
        if (!result.Changed) return true;
        await SaveMissingAsync(d, schemaName, ct);
        d.ConfigurationJson = result.ConfigJson;
        d.UpdatedAtUtc = _time.GetUtcNow();
        await _destinations.UpdateAsync(d, ct);
        return true;
    }

    /// <summary>
    /// Runs after the schema was saved. A destination or review that fails is logged and skipped; the others still update.
    /// <paramref name="renameColumns"/> lists the database destinations whose columns the person agreed to rename with their fields.
    /// <paramref name="schema"/> is the schema as saved; its line-item tables without a setting are treated like the others.
    /// Columns are renamed while no export writes to the destination. When running exports take too long, nothing is renamed there.
    /// </summary>
    public async Task<SchemaChangeOutcome> ApplyAsync(string schemaName, IReadOnlyList<SchemaFieldChange> changes, string? fromVersion, string? toVersion, CancellationToken ct,
        IReadOnlyCollection<Guid>? renameColumns = null, SchemaDefinition? schema = null)
    {
        if (changes.Count == 0) return new SchemaChangeOutcome(0, 0);

        var updated = 0;
        var notRenamed = 0;
        foreach (var d in await _destinations.GetAllByTenantAsync(DestinationTenant, ct))
        {
            try
            {
                var (settings, lineItems) = WithLineItemTables(d, schemaName, changes, schema);
                var result = DestinationSchemaReconciler.Reconcile(d.DestinationType, settings, schemaName, changes);
                if (!result.Changed) continue;
                await using var tables = _operations is not null && result.ColumnRenames is { Count: > 0 } ? await _operations.HoldTablesAsync(DestinationTenant, d.ConfigurationJson, alone: true, ct) : null;
                if (lineItems.Count > 0)
                {
                    await SaveMissingAsync(d, schemaName, ct);
                    foreach (var job in _exports is null ? [] : await _exports.UnfinishedAsync(d.Id.ToString(), ct))
                        if (string.Equals(job.SchemaId, schemaName, StringComparison.OrdinalIgnoreCase) && job.MappingSnapshot is { } saved)
                            await _exports!.ReplaceMappingAsync(job.Id, ExportMappingSnapshot.AddLineItemTables(saved, lineItems), ct);
                    d.ConfigurationJson = settings;
                }

                if (tables?.Problem is { } problem)
                {
                    _logger.LogWarning("Schema change: no column of destination {DestinationId} is renamed: {Problem}", d.Id, problem);
                    if (renameColumns?.Contains(d.Id) == true) notRenamed++;
                    await SaveMappingAsync(d, schemaName, changes, [], ct);
                    updated++;
                    continue;
                }

                var offer = await ColumnRenamesAsync(d, schemaName, changes, ct);
                if (renameColumns?.Contains(d.Id) == true)
                {
                    // Nothing to rename: no longer possible since the preview.
                    if (offer.Renames.Count > 0 && await RenameColumnsAsync(d, schemaName, changes, offer.Renames, offer.NewColumns, ct)) { updated++; continue; }
                    notRenamed++;
                }

                if (offer.NewColumns.Count > 0 && await RenameColumnsAsync(d, schemaName, changes, [], offer.NewColumns, ct)) { updated++; continue; }

                await SaveMappingAsync(d, schemaName, changes, [], ct);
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
        return new SchemaChangeOutcome(updated, reprocessing, notRenamed);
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
