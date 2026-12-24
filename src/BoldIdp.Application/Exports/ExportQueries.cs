using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Exports;

public sealed record ExportListItem(Guid Id, Guid DocumentId, string? DocumentName, string Status, string DestinationName, int Attempts, string CorrelationId, DateTimeOffset CreatedOn, DateTimeOffset UpdatedOn, string DestinationId = "", bool CanRetry = false);

public sealed record ExportListResponse(IReadOnlyList<ExportListItem> Items, int Page, int PageSize, int Total);

public sealed record ExportDestinationInfo(string Id, string Name);

public sealed record ExportMappingInfo(string Id, string Version);

public sealed record ExportDetails(Guid Id, Guid DocumentId, string? DocumentName, string Status, ExportDestinationInfo Destination, ExportMappingInfo Mapping, int Attempts, int MaximumAttempts, string? FailureReason, string CorrelationId, string PayloadHash, DateTimeOffset CreatedOn, DateTimeOffset UpdatedOn, DateTimeOffset? LastAttemptOn, bool CanRetry = false);

public sealed record ExportHistoryEvent(string Event, DateTimeOffset Timestamp, string CorrelationId, string? Detail);

public sealed record ExportHistoryResponse(Guid ExportId, IReadOnlyList<ExportHistoryEvent> Events);

public sealed record ExportAttemptItem(int AttemptNumber, string Result, string ResponseCode, string? FailureReason, DateTimeOffset StartedAt, DateTimeOffset CompletedAt, double DurationMs, string CorrelationId, string RequestPayload, string ResponsePayload);

/// <summary>Attempts in chronological order plus the stored payload snapshot (AC-ATT-003, AC-PAY-003).</summary>
public sealed record ExportAttemptsResponse(Guid ExportId, string PayloadSnapshot, string PayloadHash, IReadOnlyList<ExportAttemptItem> Attempts);

public sealed record DocumentExportStatusResponse(Guid DocumentId, string DocumentStatus, string ExportStatus, Guid? ExportId);

/// <summary>Read side of the Export Runtime (S-009A §13). Single tenant; no writes.</summary>
public sealed class ExportQueryService
{
    public const int MaxPageSize = 100;
    public const string NotExported = "NotExported";

    private readonly IExportJobRepository _jobs;
    private readonly IExportEventRepository _events;
    private readonly IDeliveryAttemptRepository _attempts;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;
    private readonly BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? _destinations;

    public ExportQueryService(IExportJobRepository jobs, IExportEventRepository events, IDeliveryAttemptRepository attempts, BoldIdp.Domain.IDocumentRepository documents, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null, BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? destinations = null)
    {
        _destinations = destinations;
        _jobs = jobs;
        _events = events;
        _attempts = attempts;
        _documents = documents;
        _scope = scope;
    }

    // FR-011: exports are read with Review.Read; only exports of documents in that scope are listed or opened (404 otherwise, D-06).
    private async Task<BoldIdp.Application.Identity.SchemaAccess> AccessAsync(CancellationToken ct) =>
        _scope is null ? BoldIdp.Application.Identity.SchemaAccess.All : await _scope.ForAsync(BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Read, ct);

    private async Task<ExportJob> GetInScopeAsync(Guid id, CancellationToken ct)
    {
        var job = await _jobs.GetAsync(id, ct) ?? throw new ExportNotFoundException(id);
        var access = await AccessAsync(ct);
        if (!access.IsAll && !access.Covers((await _documents.GetByIdAsync(job.DocumentId, ct))?.SchemaName))
        {
            throw new ExportNotFoundException(id);
        }

        return job;
    }

    /// <exception cref="ArgumentException">An unknown status filter.</exception>
    public async Task<ExportListResponse> ListAsync(int page, int pageSize, string? status, Guid? documentId, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        ExportStatus? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ExportStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
                throw new ArgumentException($"Unknown export status '{status}'.", nameof(status));
            wanted = parsed;
        }

        var access = await AccessAsync(cancellationToken);
        IReadOnlyCollection<Guid>? inScope = access.IsAll
            ? null
            : (await _documents.GetAllAsync(cancellationToken)).Where(d => access.Covers(d.SchemaName)).Select(d => d.Id).ToHashSet();
        var found = await _jobs.QueryAsync(wanted, documentId, inScope, page, pageSize, cancellationToken);
        var names = await DestinationNamesAsync(cancellationToken);
        var items = new List<ExportListItem>();
        foreach (var job in found.Items)
        {
            var documentName = await DocumentNameAsync(job.DocumentId, cancellationToken);
            items.Add(new ExportListItem(job.Id, job.DocumentId, documentName, job.Status.ToString(), DestinationName(job.DestinationId, names), job.Attempts, job.CorrelationId, job.CreatedOn, job.UpdatedOn, job.DestinationId, documentName is not null && CanRetry(job, names)));
        }

        return new ExportListResponse(items, page, pageSize, found.Total);
    }

    public async Task<ExportDetails> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var job = await GetInScopeAsync(id, cancellationToken);
        var names = await DestinationNamesAsync(cancellationToken);
        var documentName = await DocumentNameAsync(job.DocumentId, cancellationToken);
        return new ExportDetails(job.Id, job.DocumentId, documentName, job.Status.ToString(),
            new ExportDestinationInfo(job.DestinationId, DestinationName(job.DestinationId, names)), new ExportMappingInfo(job.ExportMappingId, job.ExportMappingVersion),
            job.Attempts, ExportJob.MaximumAttempts, job.FailureReason, job.CorrelationId, job.PayloadHash, job.CreatedOn, job.UpdatedOn, job.LastAttemptOn, documentName is not null && CanRetry(job, names));
    }

    public async Task<ExportHistoryResponse> GetHistoryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        _ = await GetInScopeAsync(id, cancellationToken);
        var events = (await _events.GetByExportJobAsync(id, cancellationToken)).OrderBy(e => e.OccurredAt)
            .Select(e => new ExportHistoryEvent(e.EventType, e.OccurredAt, e.CorrelationId, e.Detail)).ToList();
        return new ExportHistoryResponse(id, events);
    }

    public async Task<ExportAttemptsResponse> GetAttemptsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var job = await GetInScopeAsync(id, cancellationToken);
        var attempts = (await _attempts.GetByExportJobAsync(id, cancellationToken))
            .Select(a => new ExportAttemptItem(a.AttemptNumber, a.Result, a.ResponseCode, a.FailureReason, a.StartedAt, a.CompletedAt, a.Duration.TotalMilliseconds, a.CorrelationId, a.RequestPayload, a.ResponsePayload)).ToList();
        return new ExportAttemptsResponse(id, job.PayloadSnapshot, job.PayloadHash, attempts);
    }

    /// <exception cref="DocumentNotFoundForExportException">The document does not exist.</exception>
    public async Task<DocumentExportStatusResponse> GetDocumentExportStatusAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var document = await _documents.GetByIdAsync(documentId, cancellationToken) ?? throw new DocumentNotFoundForExportException(documentId);
        var access = await AccessAsync(cancellationToken);
        if (!access.IsAll && !access.Covers(document.SchemaName))
        {
            throw new DocumentNotFoundForExportException(documentId);
        }

        var shown = NeedsAttentionFirst(await _jobs.GetByDocumentAsync(documentId, cancellationToken));
        return new DocumentExportStatusResponse(documentId, document.Status.ToString(), shown?.Status.ToString() ?? NotExported, shown?.Id);
    }

    private static readonly ExportStatus[] AttentionOrder =
        [ExportStatus.FailedPermanent, ExportStatus.Failed, ExportStatus.Exporting, ExportStatus.Queued, ExportStatus.Pending, ExportStatus.Exported];

    /// <summary>
    /// The export that stands for the whole document: the latest one of each destination counts, and a failure or unfinished export
    /// is never hidden by another destination's success. An error that belongs to no destination counts until a later export replaces it.
    /// </summary>
    private static ExportJob? NeedsAttentionFirst(IReadOnlyCollection<ExportJob> jobs)
    {
        var newest = jobs.OrderByDescending(j => j.CreatedOn).ToList();
        return newest.DistinctBy(j => j.DestinationId)
            .Where(j => j.DestinationId.Length > 0 || j == newest[0])
            .OrderBy(j => Array.IndexOf(AttentionOrder, j.Status))
            .FirstOrDefault();
    }

    /// <summary>Null when the document was deleted; its export cannot be retried then.</summary>
    private async Task<string?> DocumentNameAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _documents.GetByIdAsync(documentId, cancellationToken);
        if (document is null) return null;
        return !string.IsNullOrWhiteSpace(document.DisplayFileName) ? document.DisplayFileName : document.OriginalFileName;
    }

    /// <summary>The saved destinations by id; null when there are none to look up.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>?> DestinationNamesAsync(CancellationToken cancellationToken) =>
        _destinations is null ? null : (await _destinations.GetAllByTenantAsync(ExportExecutor.DefaultTenantId, cancellationToken)).ToDictionary(d => d.Id, d => d.Name);

    private static bool CanRetry(ExportJob job, IReadOnlyDictionary<Guid, string>? names) =>
        job.Status == ExportStatus.FailedPermanent && !(names is not null && Guid.TryParse(job.DestinationId, out var id) && !names.ContainsKey(id));

    private static string DestinationName(string destinationId, IReadOnlyDictionary<Guid, string>? names)
    {
        if (names is not null && Guid.TryParse(destinationId, out var id))
        {
            return names.GetValueOrDefault(id, "Deleted destination");
        }

        var colon = destinationId.LastIndexOf(':');
        return colon >= 0 && colon < destinationId.Length - 1 ? destinationId[(colon + 1)..] : destinationId;
    }
}

public sealed class DocumentNotFoundForExportException(Guid id) : Exception($"Document {id} was not found.");
