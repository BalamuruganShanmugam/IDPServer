using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Reviews;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.Application.Monitoring;

/// <summary>Live documents grouped by status, stage and schema.</summary>
public sealed record LiveDocumentCount(DocumentStatus Status, ProcessingStage Stage, string? SchemaName, int Count);

/// <summary>A document that reached a final state (Completed, Ready or Rejected) and when.</summary>
public sealed record FinishedDocumentRow(Guid DocumentId, DocumentStatus Status, string? SchemaName, DateTimeOffset CreatedAt, DateTimeOffset FinishedAt);

/// <summary>One field of a decided review: its name, whether the reviewer changed the value, and whether it was empty before and after review (nothing to extract).</summary>
public sealed record ReviewedFieldRow(string FieldName, bool Corrected, bool Empty = false);

/// <summary>A decided (approved or rejected) review with what the reviewer changed.</summary>
public sealed record DecidedReviewRow(
    Guid DocumentId,
    bool Approved,
    bool TypeOverridden,
    bool Classified,
    string? SchemaName,
    DateTimeOffset? StartedAt,
    DateTimeOffset DecidedAt,
    IReadOnlyList<ReviewedFieldRow> Fields);

/// <summary>A processing job: when it started and, once Completed or Failed, when it finished.</summary>
public sealed record ProcessingRunRow(Guid DocumentId, string? SchemaName, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

/// <summary>A document's error or warning history entry.</summary>
public sealed record DocumentEventRow(Guid DocumentId, string DocumentName, string? SchemaName, string Action, DateTimeOffset At, IReadOnlyDictionary<string, string> Metadata);

/// <summary>
/// Read-only facts behind Home, Monitor and Analytics (ST-011), always for one tenant and a bounded period.
/// The database store answers in SQL (grouped counts, narrow column projections, no change tracking); this default works on the repositories.
/// </summary>
public interface IMonitoringReadStore
{
    Task<IReadOnlyList<LiveDocumentCount>> CountLiveDocumentsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Documents received in [from, to), by bucket start.</summary>
    /// <remarks><paramref name="schemaNames"/>: null counts every document; otherwise only those schemas plus documents not yet classified.</remarks>
    Task<IReadOnlyDictionary<DateTimeOffset, int>> CountReceivedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, TimeInterval interval, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default);

    /// <summary>Raw intake source values of documents received in [from, to).</summary>
    Task<IReadOnlyDictionary<string, int>> CountSourcesAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FinishedDocumentRow>> GetFinishedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DecidedReviewRow>> GetDecidedReviewsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>Processing jobs that overlap [from, to): started before <paramref name="to"/> and not finished before <paramref name="from"/>.</summary>
    Task<IReadOnlyList<ProcessingRunRow>> GetProcessingRunsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>Exports of the tenant's documents that are not delivered yet (pending, queued, exporting or retrying).</summary>
    Task<int> CountPendingExportsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default);

    /// <summary>History entries of documents changed since <paramref name="from"/> whose action is one of <paramref name="actions"/>.</summary>
    Task<IReadOnlyList<DocumentEventRow>> GetDocumentEventsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions, CancellationToken cancellationToken = default);
}

/// <summary>Shared rules for both stores, so they give the same answers.</summary>
public static class MonitoringFacts
{
    public const string JobCompleted = "Completed";
    public const string JobFailed = "Failed";

    public static readonly DocumentStatus[] LiveStatuses = [DocumentStatus.Uploaded, DocumentStatus.Processing, DocumentStatus.ReviewRequired];

    public static readonly DocumentStatus[] FinishedStatuses = [DocumentStatus.Completed, DocumentStatus.Ready, DocumentStatus.Rejected];

    public static readonly ExportStatus[] PendingExportStatuses = [ExportStatus.Pending, ExportStatus.Queued, ExportStatus.Exporting, ExportStatus.Failed];

    public static bool IsFinishedJob(string status) =>
        string.Equals(status, JobCompleted, StringComparison.OrdinalIgnoreCase) || string.Equals(status, JobFailed, StringComparison.OrdinalIgnoreCase);

    /// <summary>When a finished document finished: the review decision when there was one, otherwise its last update.</summary>
    public static DateTimeOffset FinishedAt(DocumentContext document) => document.ReviewCompletedAtUtc ?? document.UpdatedAtUtc;

    /// <summary>Schema filter shared by both stores and the scoped store: null is all; an unclassified item (no schema) is always kept.</summary>
    public static bool InSchemas(string? schemaName, IReadOnlyCollection<string>? schemaNames) =>
        schemaNames is null || schemaName is null || schemaNames.Contains(schemaName, StringComparer.OrdinalIgnoreCase);

    public static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static DecidedReviewRow ToDecided(Review review, bool typeOverridden, bool classified, string? schemaName)
    {
        var approved = review.ReviewStatus == ReviewStatus.Approved;
        var originals = review.OriginalFields.ToDictionary(f => f.Id);
        var fields = approved && review.ApprovedData is { } data
            ? data.Fields.Select(f => new ReviewedFieldRow(f.FieldName,
                originals.TryGetValue(f.Id, out var original) && !string.Equals(original.FieldValue, f.FieldValue, StringComparison.Ordinal),
                string.IsNullOrWhiteSpace(f.FieldValue) && (!originals.TryGetValue(f.Id, out var before) || string.IsNullOrWhiteSpace(before.FieldValue)))).ToArray()
            : Array.Empty<ReviewedFieldRow>();
        var decided = review.ApprovedAt ?? review.RejectedAt ?? review.CompletedAt ?? review.UpdatedAt;
        return new DecidedReviewRow(review.DocumentId, approved, typeOverridden, classified, schemaName ?? review.SchemaName,
            review.StartedAt is { } started ? Utc(started) : null, Utc(decided), fields);
    }

    /// <summary>A document counts as classified when the classifier assigned a real type: not empty, "Unknown" or the generic "Document Classifier".</summary>
    public static bool IsClassified(string? documentType)
    {
        var type = documentType?.Trim() ?? string.Empty;
        return type.Length > 0
            && !type.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            && !type.Equals("Document Classifier", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTypeOverridden(string? classificationSource) =>
        string.Equals(classificationSource, nameof(BoldIdp.Domain.ClassificationSource.ManualOverride), StringComparison.Ordinal);
}

/// <summary>Default store over the repositories (InMemory provider). Same rules as the database store.</summary>
public sealed class RepositoryMonitoringReadStore : IMonitoringReadStore
{
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IReviewRepository _reviews;
    private readonly IProcessingJobRepository _jobs;
    private readonly IExportJobRepository _exports;

    public RepositoryMonitoringReadStore(BoldIdp.Domain.IDocumentRepository documents, IReviewRepository reviews, IProcessingJobRepository jobs, IExportJobRepository exports)
    {
        _documents = documents;
        _reviews = reviews;
        _jobs = jobs;
        _exports = exports;
    }

    private async Task<IReadOnlyList<DocumentContext>> TenantDocumentsAsync(Guid tenantId, CancellationToken ct) =>
        (await _documents.GetAllAsync(ct)).Where(d => d.TenantId == tenantId).ToArray();

    public async Task<IReadOnlyList<LiveDocumentCount>> CountLiveDocumentsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await TenantDocumentsAsync(tenantId, cancellationToken))
            .Where(d => MonitoringFacts.LiveStatuses.Contains(d.Status))
            .GroupBy(d => (d.Status, d.CurrentStage, d.SchemaName))
            .Select(g => new LiveDocumentCount(g.Key.Status, g.Key.CurrentStage, g.Key.SchemaName, g.Count()))
            .ToArray();

    public async Task<IReadOnlyDictionary<DateTimeOffset, int>> CountReceivedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, TimeInterval interval, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
        (await TenantDocumentsAsync(tenantId, cancellationToken))
            .Where(d => MonitoringFacts.InSchemas(d.SchemaName, schemaNames))
            .Select(d => MonitoringFacts.Utc(d.CreatedAt))
            .Where(at => at >= from && at < to)
            .GroupBy(at => MetricDefinitions.BucketOf(at, interval))
            .ToDictionary(g => g.Key, g => g.Count());

    public async Task<IReadOnlyDictionary<string, int>> CountSourcesAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
        (await TenantDocumentsAsync(tenantId, cancellationToken))
            .Where(d => MonitoringFacts.InSchemas(d.SchemaName, schemaNames))
            .Where(d => MonitoringFacts.Utc(d.CreatedAt) >= from && MonitoringFacts.Utc(d.CreatedAt) < to)
            .GroupBy(d => d.SourceSystem ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Count());

    public async Task<IReadOnlyList<FinishedDocumentRow>> GetFinishedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        (await TenantDocumentsAsync(tenantId, cancellationToken))
            .Where(d => MonitoringFacts.FinishedStatuses.Contains(d.Status))
            .Select(d => new FinishedDocumentRow(d.Id, d.Status, d.SchemaName, MonitoringFacts.Utc(d.CreatedAt), MonitoringFacts.FinishedAt(d)))
            .Where(r => r.FinishedAt >= from && r.FinishedAt < to)
            .ToArray();

    public async Task<IReadOnlyList<DecidedReviewRow>> GetDecidedReviewsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var documents = (await TenantDocumentsAsync(tenantId, cancellationToken)).ToDictionary(d => d.Id);
        return (await _reviews.ListAsync(tenantId, null, cancellationToken))
            .Where(r => r.ReviewStatus is ReviewStatus.Approved or ReviewStatus.Rejected)
            .Select(r => MonitoringFacts.ToDecided(r,
                documents.TryGetValue(r.DocumentId, out var d) && MonitoringFacts.IsTypeOverridden(d.ClassificationSource),
                documents.TryGetValue(r.DocumentId, out var dc) && MonitoringFacts.IsClassified(dc.DocumentType),
                documents.TryGetValue(r.DocumentId, out var doc) ? doc.SchemaName : null))
            .Where(r => r.DecidedAt >= from && r.DecidedAt < to)
            .ToArray();
    }

    public async Task<IReadOnlyList<ProcessingRunRow>> GetProcessingRunsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var documents = (await TenantDocumentsAsync(tenantId, cancellationToken)).ToDictionary(d => d.Id);
        return (await _jobs.GetAllAsync(cancellationToken))
            .Where(j => documents.ContainsKey(j.DocumentId))
            .Select(j => new ProcessingRunRow(j.DocumentId, documents[j.DocumentId].SchemaName, j.CreatedAtUtc, MonitoringFacts.IsFinishedJob(j.Status) ? j.UpdatedAtUtc : null))
            .Where(r => r.CreatedAt < to && (r.FinishedAt is null || r.FinishedAt >= from))
            .ToArray();
    }

    public async Task<int> CountPendingExportsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default)
    {
        var scoped = (await TenantDocumentsAsync(tenantId, cancellationToken)).Where(d => MonitoringFacts.InSchemas(d.SchemaName, schemaNames)).ToArray();
        var documents = scoped.Select(d => d.Id).ToHashSet();
        var jobs = (await _exports.GetAllAsync(cancellationToken)).Where(e => documents.Contains(e.DocumentId)).ToArray();
        var withJob = jobs.Select(e => e.DocumentId).ToHashSet();
        // Approved and auto-approved documents have left Review and are in Export even before an export job exists.
        var approvedWithoutJob = scoped.Count(d => (d.Status == DocumentStatus.Completed || d.Status == DocumentStatus.Ready) && !withJob.Contains(d.Id));
        return jobs.Count(e => MonitoringFacts.PendingExportStatuses.Contains(e.Status)) + approvedWithoutJob;
    }

    public async Task<IReadOnlyList<DocumentEventRow>> GetDocumentEventsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions, CancellationToken cancellationToken = default) =>
        (await TenantDocumentsAsync(tenantId, cancellationToken))
            .Where(d => d.UpdatedAtUtc >= from)
            .SelectMany(d => MonitoringEvents.Select(d.Id, d.DisplayFileName.Length > 0 ? d.DisplayFileName : d.OriginalFileName, d.SchemaName, d.AuditTrail, from, to, actions))
            .ToArray();
}

public static class MonitoringEvents
{
    /// <summary>Audit entries of one document whose action (before any ":detail") is wanted and whose time is in [from, to).</summary>
    public static IEnumerable<DocumentEventRow> Select(Guid documentId, string name, string? schema, IEnumerable<AuditEntry> trail, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions)
    {
        foreach (var entry in trail)
        {
            var colon = entry.Action.IndexOf(':');
            var action = colon > 0 ? entry.Action[..colon] : entry.Action;
            if (!actions.Contains(action) || entry.CreatedAtUtc < from || entry.CreatedAtUtc >= to)
            {
                continue;
            }

            var metadata = new Dictionary<string, string>(entry.Metadata, StringComparer.Ordinal);
            if (colon > 0 && !metadata.ContainsKey(HistoryEventTypes.ErrorMetadata.Message))
            {
                metadata[HistoryEventTypes.ErrorMetadata.Message] = entry.Action[(colon + 1)..];
            }

            yield return new DocumentEventRow(documentId, name, schema, action, entry.CreatedAtUtc, metadata);
        }
    }
}
