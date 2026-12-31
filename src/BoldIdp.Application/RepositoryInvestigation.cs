using IReviewRepository = BoldIdp.Application.Abstractions.Repositories.IReviewRepository;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using MediatR;
using Microsoft.Extensions.Logging;
using IReviewAuditRepository = BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository;

namespace BoldIdp.Application.Documents;

public enum DocumentLifecycleState
{
    Upload,
    Queued,
    Extracted,
    ReviewRequired,
    ReviewCompleted,
    Completed,
    Failed
}

public sealed record GetDocumentInvestigationQuery(Guid DocumentId, bool CanDownload, Guid? TenantId = null) : IRequest<DocumentInvestigationDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentFieldsQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<IReadOnlyList<RepositoryFieldDto>?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

/// <summary>Review-side entry to the canonical document history: resolves the review's document and delegates to <see cref="GetDocumentHistoryQuery"/>.</summary>
public sealed record GetReviewHistoryQuery(Guid TenantId, Guid ReviewId, string? Category = null, string? PerformedBy = null, string? EventType = null, DateTime? From = null, DateTime? To = null)
    : IRequest<IReadOnlyList<DocumentHistoryEventDto>>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.AuditRead;
}

public sealed class GetReviewHistoryQueryHandler : IRequestHandler<GetReviewHistoryQuery, IReadOnlyList<DocumentHistoryEventDto>>
{
    private readonly BoldIdp.Application.Reviews.Authorization.ReviewTenantGuard _guard;
    private readonly IMediator _mediator;

    public GetReviewHistoryQueryHandler(BoldIdp.Application.Reviews.Authorization.ReviewTenantGuard guard, IMediator mediator)
    {
        _guard = guard;
        _mediator = mediator;
    }

    public async Task<IReadOnlyList<DocumentHistoryEventDto>> Handle(GetReviewHistoryQuery request, CancellationToken ct)
    {
        var review = await _guard.GetReviewAsync(request.TenantId, request.ReviewId, ct);
        return await _mediator.Send(new GetDocumentHistoryQuery(review.DocumentId, request.TenantId, request.Category, request.PerformedBy, request.EventType, request.From, request.To), ct)
            ?? Array.Empty<DocumentHistoryEventDto>();
    }
}

public sealed record GetDocumentSummaryQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<RepositorySummaryDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentHistoryQuery(
    Guid DocumentId,
    Guid? TenantId = null,
    string? Category = null,
    string? PerformedBy = null,
    string? EventType = null,
    DateTime? From = null,
    DateTime? To = null) : IRequest<IReadOnlyList<DocumentHistoryEventDto>?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

internal static class RepositoryInvestigation
{
    public const double LowConfidenceThreshold = 80d;
    public const double DuplicateWindowSeconds = 2d;

    private static readonly string[] StepNames = ["Upload", "Queued", "Extracted", "Review Required", "Completed"];

    public static async Task<Review?> FindReviewAsync(IReviewRepository reviews, DocumentContext document, CancellationToken ct)
    {
        return (await reviews.GetByDocumentIdAsync(document.TenantId, document.Id, ct)).FirstOrDefault();
    }

    /// <summary>
    /// Looks up the reviews of the given documents with one query per tenant (not per row) and returns the newest review id
    /// per document. Documents without a review are absent from the result.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, (Guid Id, string Status)>> ReviewIdsByDocumentAsync(IReviewRepository reviews, IEnumerable<DocumentContext> documents, CancellationToken ct)
    {
        var wanted = documents.Select(d => d.Id).ToHashSet();
        var result = new Dictionary<Guid, (Guid Id, string Status)>();
        foreach (var tenantId in documents.Select(d => d.TenantId).Distinct())
        {
            // ListAsync is newest first, so the first review seen for a document is the one FindReviewAsync would return.
            foreach (var review in await reviews.ListAsync(tenantId, null, ct))
            {
                if (wanted.Contains(review.DocumentId)) result.TryAdd(review.DocumentId, (review.Id, review.ReviewStatus.ToString()));
            }
        }

        return result;
    }

    public static DocumentRepositoryDto WithReview(DocumentRepositoryDto dto, IReadOnlyDictionary<Guid, (Guid Id, string Status)> reviewIds) =>
        reviewIds.TryGetValue(dto.DocumentId, out var review) ? dto with { HasReview = true, ReviewId = review.Id, ReviewStatus = review.Status } : dto;

    public static DocumentLifecycleState ResolveState(DocumentContext document, Review? review)
    {
        if (document.Status == DocumentStatus.Failed)
        {
            return DocumentLifecycleState.Failed;
        }

        if (document.Status is DocumentStatus.Completed or DocumentStatus.Ready or DocumentStatus.Archived)
        {
            return DocumentLifecycleState.Completed;
        }

        if (review is { IsTerminal: true })
        {
            return DocumentLifecycleState.ReviewCompleted;
        }

        if (document.Status == DocumentStatus.ReviewRequired)
        {
            return DocumentLifecycleState.ReviewRequired;
        }

        if (document.ExtractionResult is not null || document.CurrentStage == ProcessingStage.ExtractionCompleted)
        {
            return DocumentLifecycleState.Extracted;
        }

        return document.Status == DocumentStatus.Uploaded && document.CurrentStage == ProcessingStage.Registered
            ? DocumentLifecycleState.Upload
            : DocumentLifecycleState.Queued;
    }

    public static RepositoryLifecycleDto BuildLifecycle(DocumentContext document, Review? review)
    {
        var state = ResolveState(document, review);
        var failed = state == DocumentLifecycleState.Failed;
        var reached = failed
            ? (document.ExtractionResult is not null ? 2 : document.CurrentStage == ProcessingStage.Registered ? 0 : 1)
            : state switch
            {
                DocumentLifecycleState.Upload => 0,
                DocumentLifecycleState.Queued => 1,
                DocumentLifecycleState.Extracted => 2,
                DocumentLifecycleState.ReviewRequired => 3,
                DocumentLifecycleState.ReviewCompleted => 3,
                _ => 4
            };

        DateTime? At(string action) => document.AuditTrail.Where(a => a.Action == action).OrderBy(a => a.CreatedAtUtc).Select(a => (DateTime?)a.CreatedAtUtc.UtcDateTime).FirstOrDefault();
        var times = new DateTime?[]
        {
            document.UploadedAtUtc.UtcDateTime,
            At("ProcessingStarted"),
            At("ExtractionCompleted"),
            At("ReviewRequired"),
            state == DocumentLifecycleState.Completed ? document.UpdatedAtUtc.UtcDateTime : null
        };

        var steps = new List<LifecycleStepDto>();
        for (var i = 0; i < StepNames.Length; i++)
        {
            var done = i < reached || (i == reached && (state == DocumentLifecycleState.Completed || state == DocumentLifecycleState.ReviewCompleted));
            steps.Add(new LifecycleStepDto
            {
                Name = StepNames[i],
                Completed = done,
                Current = i == reached && !done && !failed,
                Failed = failed && i == reached,
                CompletedAt = done ? times[i] : null
            });
        }

        return new RepositoryLifecycleDto { CurrentState = state.ToString(), CurrentStep = reached + 1, TotalSteps = StepNames.Length, Steps = steps };
    }

    public static IReadOnlyList<RepositoryFieldDto> BuildFields(DocumentContext document, DocumentExtraction? extraction)
    {
        return DocumentMappingProfile.ToExtractionSummaryDto(document, extraction).Fields
            .Select(f => new RepositoryFieldDto
            {
                FieldId = f.FieldId,
                FieldName = f.FieldName,
                FieldValue = f.FieldValue,
                Confidence = f.Confidence,
                PageNumber = f.LocationMetadata?.PageNumber > 0 ? f.LocationMetadata.PageNumber : f.PageNumber,
                BoundingBox = f.LocationMetadata is null ? null : new BoundingBoxDto
                {
                    Page = f.LocationMetadata.PageNumber > 0 ? f.LocationMetadata.PageNumber : f.PageNumber,
                    X = f.LocationMetadata.X,
                    Y = f.LocationMetadata.Y,
                    Width = f.LocationMetadata.Width,
                    Height = f.LocationMetadata.Height
                },
                NeedsReview = f.Confidence < LowConfidenceThreshold
            })
            .ToList();
    }

    /// <summary>
    /// The extraction with the values of a review in place of the extracted ones. Fields without a value are left out. A review keeps
    /// confidence as 0 to 1, an extraction as a percentage.
    /// </summary>
    public static DocumentExtraction WithValues(DocumentContext document, DocumentExtraction? extraction, IReadOnlyList<DocumentExtractionField> values) =>
        new(document.Id, document.DocumentType ?? string.Empty, extraction?.ExtractionEngine ?? string.Empty, extraction?.ExtractionVersion ?? string.Empty,
            extraction?.OverallConfidence ?? 0m, extraction?.ExtractedAtUtc ?? document.UploadedAtUtc, values.Where(f => !string.IsNullOrWhiteSpace(f.FieldValue)).Select(f => new DocumentExtractionField
            {
                Id = f.Id,
                FieldName = f.FieldName,
                FieldValue = f.FieldValue,
                Confidence = BoldIdp.Application.Reviews.Contracts.ConfidenceScale.ToPercent(f.Confidence),
                PageNumber = f.PageNumber,
                Source = f.Source,
                ValidationStatus = f.ValidationStatus,
                LocationMetadata = f.LocationMetadata,
                ConfidenceSource = f.ConfidenceSource,
                SourceLabel = f.SourceLabel
            }).ToList());

    public static RepositorySummaryDto BuildSummary(IReadOnlyList<RepositoryFieldDto> fields, bool requiresReview) => new()
    {
        TotalFields = fields.Count,
        AverageConfidence = fields.Count == 0 ? 0m : Math.Round((decimal)fields.Average(f => f.Confidence), 1),
        LowConfidenceFields = fields.Count(f => f.NeedsReview),
        RequiresReview = requiresReview
    };

    public static async Task<IReadOnlyList<Review>> FindReviewsAsync(IReviewRepository reviews, DocumentContext document, CancellationToken ct)
    {
        return (await reviews.GetByDocumentIdAsync(document.TenantId, document.Id, ct)).ToList();
    }

    private static IReadOnlyDictionary<string, HistoryEventTypes.Definition> Catalogue => HistoryEventTypes.Catalogue;

    public static IReadOnlyCollection<string> Categories => HistoryCategories.All;

    /// <summary>
    /// The single canonical history: document audit trail + review audit ledger, normalized, de-duplicated
    /// (the review ledger wins when both sources record the same operation) and ordered newest first.
    /// </summary>
    public static IReadOnlyList<DocumentHistoryEventDto> BuildHistory(
        DocumentContext document,
        IReadOnlyCollection<Review> reviews,
        IReadOnlyCollection<ReviewAudit> reviewAudits)
    {
        var events = new List<(DocumentHistoryEventDto Event, int Order)>();
        var order = 0;
        var reviewKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var audit in reviewAudits)
        {
            if (!Catalogue.TryGetValue(audit.EventType, out var entry))
            {
                continue;
            }

            reviewKeys.Add(entry.Key);
            var meta = new Dictionary<string, string>(audit.Metadata, StringComparer.Ordinal);
            if (audit.FieldId is { } fieldId)
            {
                meta["fieldId"] = fieldId.ToString();
            }

            events.Add((new DocumentHistoryEventDto
            {
                FieldChanges = audit.FieldId is { } changedField ? [ToFieldChange(changedField, meta)] : [],
                EventType = audit.EventType,
                Description = entry.Label,
                User = audit.UserId?.ToString() ?? "system",
                Timestamp = DateTime.SpecifyKind(audit.OccurredAt, DateTimeKind.Utc),
                DocumentId = document.Id,
                ReviewId = audit.ReviewId,
                CorrelationId = meta.TryGetValue("correlationId", out var cid) ? cid : null,
                Category = entry.Category,
                Source = "Review",
                AdditionalMetadata = meta
            }, order++));
        }

        var reviewOpenedSeen = false;
        foreach (var raw in document.AuditTrail)
        {
            var action = raw.Action;
            string? detail = null;
            var colon = action.IndexOf(':');
            if (colon > 0)
            {
                detail = action[(colon + 1)..];
                action = action[..colon];
            }

            if (!Catalogue.TryGetValue(action, out var entry))
            {
                continue;
            }

            if (reviewKeys.Contains(entry.Key) && entry.Category == "Review")
            {
                continue; // already recorded by the review ledger
            }

            if (action == "DocumentReviewOpened")
            {
                if (reviewOpenedSeen)
                {
                    continue;
                }

                reviewOpenedSeen = true;
            }

            var meta = new Dictionary<string, string>(raw.Metadata, StringComparer.Ordinal);
            if (entry.Category == HistoryCategories.Review && reviews.Count > 0)
            {
                meta["reviewId"] = reviews.OrderByDescending(r => r.UpdatedAt).First().Id.ToString();
            }

            if (!string.IsNullOrWhiteSpace(detail))
            {
                meta["reason"] = detail;
            }

            events.Add((new DocumentHistoryEventDto
            {
                EventType = action,
                Description = entry.Label,
                User = raw.Actor ?? "system",
                Timestamp = raw.CreatedAtUtc.UtcDateTime,
                DocumentId = document.Id,
                ReviewId = entry.Category == "Review" ? reviews.OrderByDescending(r => r.UpdatedAt).FirstOrDefault()?.Id : null,
                CorrelationId = raw.CorrelationId,
                Category = entry.Category,
                Source = "Document",
                AdditionalMetadata = meta
            }, order++));
        }

        // Idempotent event creation: the same logical event (document, canonical key, correlation) within a short window survives once.
        var survivors = new List<(DocumentHistoryEventDto Event, int Order)>();
        foreach (var candidate in events.OrderBy(x => x.Order))
        {
            var key = Catalogue.TryGetValue(candidate.Event.EventType, out var def) ? def.Key : candidate.Event.EventType;
            var repeatable = def.Category is HistoryCategories.UserAction || key is HistoryEventTypes.DocumentStatusChanged;
            var duplicate = !repeatable && survivors.Any(x =>
                x.Event.Source == candidate.Event.Source
                && (Catalogue.TryGetValue(x.Event.EventType, out var d2) ? d2.Key : x.Event.EventType) == key
                && string.Equals(x.Event.CorrelationId, candidate.Event.CorrelationId, StringComparison.Ordinal)
                && x.Event.User == candidate.Event.User
                && Math.Abs((x.Event.Timestamp - candidate.Event.Timestamp).TotalSeconds) <= DuplicateWindowSeconds
                && key is not (HistoryEventTypes.FieldModified or HistoryEventTypes.FieldValidated or HistoryEventTypes.FieldCorrected or HistoryEventTypes.ReviewDraftSaved));
            if (!duplicate)
            {
                survivors.Add(candidate);
            }
        }

        return survivors
            .OrderByDescending(x => x.Event.Timestamp)
            .ThenByDescending(x => x.Order)
            .Select(x => x.Event)
            .ToList();
    }

    // Same mapping as the review audit's fieldChanges (GetReviewAuditQueryHandler.ToDto) so both timelines render one model.
    private static DocumentHistoryFieldChangeDto ToFieldChange(Guid fieldId, IReadOnlyDictionary<string, string> meta)
    {
        string? Get(string k) => meta.TryGetValue(k, out var v) ? v : null;
        return new DocumentHistoryFieldChangeDto(fieldId, Get("fieldName"),
            new DocumentHistoryFieldValueDto(Get("beforeValue"), Get("beforeStatus"), Get("beforeLocationMetadata")),
            new DocumentHistoryFieldValueDto(Get("afterValue"), Get("afterStatus"), Get("afterLocationMetadata")));
    }

    public static IReadOnlyList<DocumentHistoryEventDto> Filter(IReadOnlyList<DocumentHistoryEventDto> events, GetDocumentHistoryQuery q)
    {
        IEnumerable<DocumentHistoryEventDto> result = events;
        if (!string.IsNullOrWhiteSpace(q.Category))
        {
            result = result.Where(e => string.Equals(e.Category, q.Category.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(q.PerformedBy))
        {
            result = result.Where(e => string.Equals(e.User, q.PerformedBy.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(q.EventType))
        {
            result = result.Where(e => string.Equals(e.EventType, q.EventType.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (q.From is { } from)
        {
            result = result.Where(e => e.Timestamp >= from);
        }

        if (q.To is { } to)
        {
            result = result.Where(e => e.Timestamp <= to);
        }

        return result.ToList();
    }

    /// <summary>
    /// Lifecycle consistency engine: detects impossible timelines (e.g. Approved without Review Started). Never fails a request;
    /// callers log the returned anomalies as warnings.
    /// </summary>
    public static IReadOnlyList<string> FindAnomalies(IReadOnlyCollection<DocumentHistoryEventDto> history)
    {
        var keys = history.Select(h => Catalogue.TryGetValue(h.EventType, out var d) ? d.Key : h.EventType).ToHashSet(StringComparer.Ordinal);
        var anomalies = new List<string>();
        void Require(string present, string needed)
        {
            if (keys.Contains(present) && !keys.Contains(needed))
            {
                anomalies.Add($"{present} without {needed}");
            }
        }

        Require(HistoryEventTypes.ReviewApproved, HistoryEventTypes.ReviewStarted);
        Require(HistoryEventTypes.ReviewRejected, HistoryEventTypes.ReviewStarted);
        Require(HistoryEventTypes.ReviewStarted, HistoryEventTypes.ReviewRequired);
        Require(HistoryEventTypes.ExtractionCompleted, HistoryEventTypes.ProcessingStarted);
        Require(HistoryEventTypes.OcrCompleted, HistoryEventTypes.OcrStarted);
        Require(HistoryEventTypes.ClassificationCompleted, HistoryEventTypes.ClassificationStarted);
        Require(HistoryEventTypes.ExtractionCompleted, HistoryEventTypes.ExtractionStarted);
        return anomalies;
    }

    /// <summary>Lists lifecycle events a document of this state should have but does not (audit completeness).</summary>
    public static IReadOnlyList<string> FindMissingHistory(DocumentContext document, IReadOnlyCollection<DocumentHistoryEventDto> history)
    {
        var types = history.Select(h => h.EventType).ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();
        if (!types.Contains("DocumentRegistered"))
        {
            missing.Add("DocumentRegistered");
        }

        if (document.Status != DocumentStatus.Uploaded && !types.Contains("ProcessingStarted"))
        {
            missing.Add("ProcessingStarted");
        }

        if (document.Status == DocumentStatus.ReviewRequired && !types.Contains("ReviewRequired"))
        {
            missing.Add("ReviewRequired");
        }

        if (document.CurrentStage == ProcessingStage.Approved && !types.Contains("ReviewApproved"))
        {
            missing.Add("ReviewApproved");
        }

        return missing;
    }
}

public sealed class RepositoryInvestigationHandlers :
    IRequestHandler<GetDocumentInvestigationQuery, DocumentInvestigationDto?>,
    IRequestHandler<GetDocumentFieldsQuery, IReadOnlyList<RepositoryFieldDto>?>,
    IRequestHandler<GetDocumentSummaryQuery, RepositorySummaryDto?>,
    IRequestHandler<GetDocumentHistoryQuery, IReadOnlyList<DocumentHistoryEventDto>?>
{
    private readonly IDocumentRepository _documents;
    private readonly IDocumentExtractionRepository _extractions;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _reviewAudits;
    private readonly ILogger<RepositoryInvestigationHandlers> _logger;
    private readonly BoldIdp.Application.Exports.DocumentExportStatuses? _exports;

    public RepositoryInvestigationHandlers(
        IDocumentRepository documents,
        IDocumentExtractionRepository extractions,
        IReviewRepository reviews,
        IReviewAuditRepository reviewAudits,
        ILogger<RepositoryInvestigationHandlers> logger,
        BoldIdp.Application.Exports.DocumentExportStatuses? exports = null)
    {
        _exports = exports;
        _reviewAudits = reviewAudits;
        _logger = logger;
        _documents = documents;
        _extractions = extractions;
        _reviews = reviews;
    }

    private async Task<DocumentContext?> LoadAsync(Guid id, Guid? tenantId, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(id, ct);
        return document is not null && DocumentViewerSecurity.HasTenantAccess(document, tenantId) ? document : null;
    }

    public async Task<DocumentInvestigationDto?> Handle(GetDocumentInvestigationQuery request, CancellationToken ct)
    {
        var document = await LoadAsync(request.DocumentId, request.TenantId, ct);
        if (document is null)
        {
            return null;
        }

        var review = await RepositoryInvestigation.FindReviewAsync(_reviews, document, ct);
        var extraction = await _extractions.GetByDocumentIdAsync(document.Id, ct);
        var lifecycle = RepositoryInvestigation.BuildLifecycle(document, review);
        var requiresReview = lifecycle.CurrentState == nameof(DocumentLifecycleState.ReviewRequired);
        var hasContent = document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath);

        return new DocumentInvestigationDto
        {
            Document = DocumentMappingProfile.ToRepositoryDto(document) with { HasReview = review is not null, ReviewId = review?.Id, ReviewRequired = requiresReview, Export = _exports is null ? null : await _exports.ForAsync(document.Id, ct) },
            Summary = RepositoryInvestigation.BuildSummary(RepositoryInvestigation.BuildFields(document, extraction), requiresReview),
            Lifecycle = lifecycle,
            Permissions = new DocumentPermissionsDto
            {
                CanDownload = request.CanDownload && hasContent,
                CanExport = request.CanDownload,
                CanOpenReview = review is not null,
                CanViewHistory = true
            },
            ReviewInfo = new DocumentReviewInfoDto { HasReview = review is not null, ReviewId = review?.Id, ReviewStatus = review?.ReviewStatus.ToString() }
        };
    }

    public async Task<IReadOnlyList<RepositoryFieldDto>?> Handle(GetDocumentFieldsQuery request, CancellationToken ct)
    {
        var document = await LoadAsync(request.DocumentId, request.TenantId, ct);
        if (document is null) return null;
        var extraction = await _extractions.GetByDocumentIdAsync(document.Id, ct);

        // The same choice as the download: the approved values, else the reviewer's current ones, else what was extracted.
        var reviews = await RepositoryInvestigation.FindReviewsAsync(_reviews, document, ct);
        var approved = reviews.Where(r => r.ReviewStatus == BoldIdp.Domain.Reviews.ReviewStatus.Approved && r.ApprovedData is not null).MaxBy(r => r.CompletedAt);
        var review = approved ?? reviews.Where(r => r.ReviewStatus is BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview).MaxBy(r => r.CreatedAt);
        if (review is null) return RepositoryInvestigation.BuildFields(document, extraction);

        var fields = RepositoryInvestigation.BuildFields(document, RepositoryInvestigation.WithValues(document, extraction, review.GetEffectiveFields()));
        return approved is null ? fields : fields.Select(f => f with { NeedsReview = false }).ToList();
    }

    public async Task<RepositorySummaryDto?> Handle(GetDocumentSummaryQuery request, CancellationToken ct)
    {
        var document = await LoadAsync(request.DocumentId, request.TenantId, ct);
        if (document is null)
        {
            return null;
        }

        var review = await RepositoryInvestigation.FindReviewAsync(_reviews, document, ct);
        var fields = RepositoryInvestigation.BuildFields(document, await _extractions.GetByDocumentIdAsync(document.Id, ct));
        return RepositoryInvestigation.BuildSummary(fields, RepositoryInvestigation.ResolveState(document, review) == DocumentLifecycleState.ReviewRequired);
    }

    public async Task<IReadOnlyList<DocumentHistoryEventDto>?> Handle(GetDocumentHistoryQuery request, CancellationToken ct)
    {
        var document = await LoadAsync(request.DocumentId, request.TenantId, ct);
        if (document is null)
        {
            return null;
        }

        var reviews = await RepositoryInvestigation.FindReviewsAsync(_reviews, document, ct);
        var audits = new List<ReviewAudit>();
        foreach (var review in reviews)
        {
            audits.AddRange(await _reviewAudits.GetAuditHistoryAsync(document.TenantId, review.Id, ct));
        }

        var all = RepositoryInvestigation.BuildHistory(document, reviews, audits);
        var missing = RepositoryInvestigation.FindMissingHistory(document, all);
        if (missing.Count > 0)
        {
            _logger.LogWarning("Audit history incomplete for DocumentId={DocumentId}: missing {Missing}", document.Id, string.Join(", ", missing));
        }

        var anomalies = RepositoryInvestigation.FindAnomalies(all);
        if (anomalies.Count > 0)
        {
            _logger.LogWarning("Audit history inconsistent for DocumentId={DocumentId}: {Anomalies}", document.Id, string.Join("; ", anomalies));
        }

        return RepositoryInvestigation.Filter(all, request);
    }
}
