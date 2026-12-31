using BoldIdp.Application.Monitoring;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Documents;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Processing;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BoldIdp.SharedKernel;
using ApplicationBackgroundJobQueue = Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue;
using ApplicationDocumentRepository = BoldIdp.Application.Abstractions.Repositories.IDocumentRepository;
using ApplicationExportJobRepository = BoldIdp.Application.Abstractions.Repositories.IExportJobRepository;
using ApplicationDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;

namespace BoldIdp.Application.Documents;

public sealed record UploadDocumentCommand(UploadDocumentRequest Request) : IRequest<UploadDocumentResponse>;

public sealed record GetDocumentsQuery(
    string? Status = null,
    string? Type = null,
    string? AssignedTo = null,
    double? Confidence = null,
    string? Source = null,
    string? Search = null,
    Guid? TenantId = null,
    string? Schema = null,
    int? Page = null,
    int? PageSize = null,
    string? Stage = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null) : IRequest<ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>>;

/// <param name="Page">One page with its counts; null returns every document (kept for older clients, slow with many documents).</param>
public sealed record GetDocumentRepositoryQuery(Guid? TenantId = null, DocumentPageRequest? Page = null) : IRequest<ApiResponse<DocumentRepositoryViewDto>>;

/// <summary>The confidence of the given documents, for the rows of the review queue. Documents the caller may not see are left out.</summary>
public sealed record GetDocumentConfidencesQuery(IReadOnlyList<Guid> DocumentIds) : IRequest<ApiResponse<IReadOnlyList<DocumentConfidenceDto>>>
{
    public const int MaxIds = 100;
}

/// <summary>The documents the home page shows: the newest that need review, failed or are being processed, and how many arrived per day.</summary>
/// <param name="FirstDay">The start of the first of the days to count, in the time zone of the caller.</param>
public sealed record GetHomeDocumentsQuery(DateTimeOffset? FirstDay = null, int Days = 7) : IRequest<ApiResponse<HomeDocumentsDto>>;

public sealed record GetRecentDocumentsQuery(Guid? TenantId = null, int Limit = 5) : IRequest<ApiResponse<DocumentRepositoryViewDto>>;

public sealed record GetDocumentDetailQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<ApiResponse<DocumentRepositoryDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentStatusQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<DocumentStatusDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentClassificationQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<DocumentClassificationDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record OverrideDocumentClassificationCommand(Guid DocumentId, string DocumentType, string Reason, Guid? TenantId = null, string? ViewerId = null) : IRequest<DocumentClassificationDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.DocumentPermissions.Classify;
}

public sealed record GetDocumentOcrQuery(Guid DocumentId, Guid? TenantId = null) : IRequest<ApiResponse<OcrResultResponse>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentExtractionQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null) : IRequest<DocumentExtractionDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentContentQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null, bool Download = false) : IRequest<DocumentViewerContentResult?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentContentInfoQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null, bool CanDownload = true) : IRequest<DocumentViewerAccessResult<DocumentContentInfoDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentViewerMetadataQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null, bool CanDownload = true) : IRequest<DocumentViewerAccessResult<DocumentViewerMetadataDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentViewerWorkspaceQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null, bool CanDownload = true) : IRequest<DocumentViewerAccessResult<DocumentViewerWorkspaceDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetDocumentReviewQuery(Guid DocumentId, string? ViewerId = null, Guid? TenantId = null, bool CanDownload = true) : IRequest<DocumentViewerAccessResult<DocumentReviewDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Read;
}

public sealed record UpdateDocumentReviewFieldsCommand(Guid DocumentId, IReadOnlyCollection<ReviewFieldUpdateRequest> Fields, string? ReviewerId = null, Guid? TenantId = null) : IRequest<DocumentViewerAccessResult<DocumentReviewDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record SaveDocumentReviewDraftCommand(Guid DocumentId, string? Comments = null, string? ReviewerId = null, Guid? TenantId = null) : IRequest<DocumentViewerAccessResult<DocumentReviewDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

/// <param name="Approval">The approval of the document's open review. Its ReviewId is filled in by the handler. Without it nothing is approved.</param>
public sealed record ApproveDocumentReviewCommand(Guid DocumentId, string? Comments = null, string? ReviewerId = null, Guid? TenantId = null,
    BoldIdp.Application.Reviews.Decisions.ApproveReviewCommand? Approval = null) : IRequest<DocumentViewerAccessResult<DocumentReviewDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record RejectDocumentReviewCommand(Guid DocumentId, string Reason, string? Comments = null, string? ReviewerId = null, Guid? TenantId = null) : IRequest<DocumentViewerAccessResult<DocumentReviewDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record GetDashboardQuery() : IRequest<ApiResponse<DashboardResponse>>;

public sealed record GetDocumentDashboardSummaryQuery(Guid? TenantId = null) : IRequest<ApiResponse<DocumentDashboardSummaryDto>>;

public sealed class UploadDocumentCommandValidator : AbstractValidator<UploadDocumentCommand>
{
    /// <summary>The largest file the upload accepts. Checked by the callers, before they read the file.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".png",
        ".jpg",
        ".jpeg"
    };

    private static readonly HashSet<string> SupportedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "image/png",
        "image/jpeg"
    };

    public UploadDocumentCommandValidator()
    {
        RuleFor(x => x.Request).NotNull();
        RuleFor(x => x.Request.FileName).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Request.FileName)
            .Must(HasSupportedExtension)
            .WithMessage("Only PDF, PNG and JPEG files are supported.");
        RuleFor(x => x.Request.ContentType)
            .NotEmpty()
            .MaximumLength(128)
            .Must(HasSupportedContentType)
            .WithMessage("The uploaded file type is not supported.");
        RuleFor(x => x.Request.ContentBytes).NotNull();
        RuleFor(x => x.Request.ContentBytes.Length).GreaterThan(0);
    }

    private static bool HasSupportedExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return !string.IsNullOrWhiteSpace(extension) && SupportedExtensions.Contains(extension);
    }

    private static bool HasSupportedContentType(string? contentType)
    {
        return !string.IsNullOrWhiteSpace(contentType) && SupportedContentTypes.Contains(contentType);
    }
}

public sealed class GetDocumentStatusQueryValidator : AbstractValidator<GetDocumentStatusQuery>
{
    public GetDocumentStatusQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentClassificationQueryValidator : AbstractValidator<GetDocumentClassificationQuery>
{
    public GetDocumentClassificationQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class OverrideDocumentClassificationCommandValidator : AbstractValidator<OverrideDocumentClassificationCommand>
{
    public OverrideDocumentClassificationCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.DocumentType).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give a reason for changing the type.").MaximumLength(512);
    }
}

public sealed class GetDocumentDetailQueryValidator : AbstractValidator<GetDocumentDetailQuery>
{
    public GetDocumentDetailQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentsQueryValidator : AbstractValidator<GetDocumentsQuery>
{
    public GetDocumentsQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(128).When(x => x.Status is not null);
        RuleFor(x => x.Type).MaximumLength(128).When(x => x.Type is not null);
        RuleFor(x => x.AssignedTo).MaximumLength(256).When(x => x.AssignedTo is not null);
        RuleFor(x => x.Source).MaximumLength(128).When(x => x.Source is not null);
        RuleFor(x => x.Search).MaximumLength(256).When(x => x.Search is not null);
        RuleFor(x => x.Confidence).InclusiveBetween(0, 100).When(x => x.Confidence.HasValue);
    }
}

public sealed class GetDocumentReviewWorkspaceQueryValidator : AbstractValidator<GetDocumentReviewWorkspaceQuery>
{
    public GetDocumentReviewWorkspaceQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentDashboardSummaryQueryValidator : AbstractValidator<GetDocumentDashboardSummaryQuery>
{
    public GetDocumentDashboardSummaryQueryValidator()
    {
    }
}

public sealed class GetDocumentOcrQueryValidator : AbstractValidator<GetDocumentOcrQuery>
{
    public GetDocumentOcrQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentExtractionQueryValidator : AbstractValidator<GetDocumentExtractionQuery>
{
    public GetDocumentExtractionQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentContentQueryValidator : AbstractValidator<GetDocumentContentQuery>
{
    public GetDocumentContentQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentContentInfoQueryValidator : AbstractValidator<GetDocumentContentInfoQuery>
{
    public GetDocumentContentInfoQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentViewerMetadataQueryValidator : AbstractValidator<GetDocumentViewerMetadataQuery>
{
    public GetDocumentViewerMetadataQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentViewerWorkspaceQueryValidator : AbstractValidator<GetDocumentViewerWorkspaceQuery>
{
    public GetDocumentViewerWorkspaceQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentReviewQueryValidator : AbstractValidator<GetDocumentReviewQuery>
{
    public GetDocumentReviewQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class UpdateDocumentReviewFieldsCommandValidator : AbstractValidator<UpdateDocumentReviewFieldsCommand>
{
    public UpdateDocumentReviewFieldsCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.Fields).NotNull();
        RuleForEach(x => x.Fields).ChildRules(field =>
        {
            field.RuleFor(x => x.FieldName).NotEmpty().MaximumLength(256);
            field.RuleFor(x => x.CurrentValue).MaximumLength(4000);
            field.RuleFor(x => x.ValidationStatus).MaximumLength(64);
            field.RuleFor(x => x.ValidationMessage).MaximumLength(512);
        });
    }
}

public sealed class SaveDocumentReviewDraftCommandValidator : AbstractValidator<SaveDocumentReviewDraftCommand>
{
    public SaveDocumentReviewDraftCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.Comments).MaximumLength(2000).When(x => x.Comments is not null);
    }
}

public sealed class ApproveDocumentReviewCommandValidator : AbstractValidator<ApproveDocumentReviewCommand>
{
    public ApproveDocumentReviewCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.Comments).MaximumLength(2000).When(x => x.Comments is not null);
    }
}

public sealed class RejectDocumentReviewCommandValidator : AbstractValidator<RejectDocumentReviewCommand>
{
    public RejectDocumentReviewCommandValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.Comments).MaximumLength(2000).When(x => x.Comments is not null);
    }
}

public sealed class UploadDocumentCommandHandler : IRequestHandler<UploadDocumentCommand, UploadDocumentResponse>
{
    private readonly ApplicationDocumentRepository _documentRepository;
    private readonly ApplicationProcessingJobRepository _processingJobRepository;
    private readonly ApplicationBackgroundJobQueue _backgroundJobQueue;
    private readonly ApplicationDocumentStorageService _documentStorageService;
    private readonly IDocumentRepository _legacyDocumentRepository;
    private readonly ITenantProvider _tenantProvider;
    private readonly ILogger<UploadDocumentCommandHandler> _logger;

    public UploadDocumentCommandHandler(
        ApplicationDocumentRepository documentRepository,
        ApplicationProcessingJobRepository processingJobRepository,
        ApplicationBackgroundJobQueue backgroundJobQueue,
        ApplicationDocumentStorageService documentStorageService,
        IDocumentRepository legacyDocumentRepository,
        ITenantProvider tenantProvider,
        ILogger<UploadDocumentCommandHandler>? logger = null)
    {
        _logger = logger ?? NullLogger<UploadDocumentCommandHandler>.Instance;
        _tenantProvider = tenantProvider;
        _documentRepository = documentRepository;
        _processingJobRepository = processingJobRepository;
        _backgroundJobQueue = backgroundJobQueue;
        _documentStorageService = documentStorageService;
        _legacyDocumentRepository = legacyDocumentRepository;
    }

    public async Task<UploadDocumentResponse> Handle(UploadDocumentCommand request, CancellationToken cancellationToken)
    {
        var originalFileName = Path.GetFileName(request.Request.FileName);
        var fileSize = request.Request.ContentBytes.LongLength;
        var storageDocumentId = Guid.NewGuid();
        _logger.LogInformation(
            "Upload started DocumentId={DocumentId} FileName={FileName} FileType={FileType} FileSize={FileSize}",
            storageDocumentId, originalFileName, request.Request.ContentType, fileSize);

        await using var uploadStream = new MemoryStream(request.Request.ContentBytes, writable: false);
        var uploadFile = new FormFile(uploadStream, 0, uploadStream.Length, "Document", originalFileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = request.Request.ContentType
        };

        var storagePath = await _documentStorageService.SaveAsync(uploadFile, cancellationToken);

        // The file is stored: from here on the upload is finished even if the browser disconnects. Stopping between these writes would leave a
        // document in Processing with no job to process it.
        var document = new BoldIdp.Domain.Documents.Document
        {
            Id = storageDocumentId,
            FileName = originalFileName,
            StoragePath = storagePath,
            ContentType = request.Request.ContentType,
            FileSize = fileSize,
            Status = "Processing",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await _documentRepository.SaveAsync(document, CancellationToken.None);

        var job = new DocumentProcessingJob
        {
            JobId = Guid.NewGuid(),
            DocumentId = document.Id,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        // The job row is saved below, after the document row: the database queue claims any Queued job row by polling, so a worker must never find a job whose document is not there yet.

        // TEMPORARY: incoming tenant ignored. Remove when SDK-015 Multi-Tenant Framework is implemented.
        var legacyDocument = new DocumentContext(
            _tenantProvider.GetTenantId(),
            originalFileName,
            request.Request.ContentType,
            fileSize,
            request.Request.SourceSystem,
            request.Request.SourceDocumentType,
            DocumentRegistrationNamingStrategy.ResolveCreatedBy(request.Request),
            originalFileName,
            1,
            ProcessingStage.Queued)
        {
            Id = document.Id,
            UserId = request.Request.UserId,
            CorrelationId = BoldIdp.SharedKernel.CorrelationContext.Current,
            StoragePath = storagePath,
            ContentBytes = Array.Empty<byte>(),
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            FileSize = fileSize,
            UploadedAtUtc = document.CreatedAtUtc,
            UploadedAt = document.CreatedAtUtc,
            UpdatedAtUtc = document.CreatedAtUtc
        };

        legacyDocument.AddAudit(HistoryEventTypes.DocumentUploaded, request.Request.UserId?.ToString());
        legacyDocument.AddAudit(HistoryEventTypes.DocumentRegistered, request.Request.UserId?.ToString());
        legacyDocument.TransitionTo(DocumentStatus.Processing);
        await _legacyDocumentRepository.UpsertAsync(legacyDocument, CancellationToken.None);
        await _processingJobRepository.SaveAsync(job, CancellationToken.None);

        // Queue last: the processor must find the registered document (with its creator and timestamps), never build its own.
        await _backgroundJobQueue.QueueAsync(job.JobId, CancellationToken.None);

        _logger.LogInformation(
            "Upload completed DocumentId={DocumentId} JobId={JobId} FileName={FileName} FileSize={FileSize}",
            document.Id, job.JobId, originalFileName, fileSize);

        return new UploadDocumentResponse
        {
            DocumentId = document.Id,
            DocumentStatus = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            Message = "Document uploaded and queued successfully."
        };
    }
}

public sealed class GetDocumentStatusQueryHandler : IRequestHandler<GetDocumentStatusQuery, DocumentStatusDto?>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentStatusQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<DocumentStatusDto?> Handle(GetDocumentStatusQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return null;
        }

        return DocumentMappingProfile.ToStatusDto(document);
    }
}

public sealed class GetDocumentClassificationQueryHandler : IRequestHandler<GetDocumentClassificationQuery, DocumentClassificationDto?>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentClassificationQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<DocumentClassificationDto?> Handle(GetDocumentClassificationQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return null;
        }

        return DocumentMappingProfile.ToClassificationDto(document);
    }
}

/// <summary>
/// A person sets the type of a document in review. The open review is closed as replaced and the saved text is matched to the schema of
/// the new type, which opens a fresh review; the document is never approved automatically (ST-SCHSEL 10, 12).
/// </summary>
public sealed class OverrideDocumentClassificationCommandHandler : IRequestHandler<OverrideDocumentClassificationCommand, DocumentClassificationDto?>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Processing.ISchemaResolver _schemaResolver;

    private readonly BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource? _activePackages;
    private readonly BoldIdp.Application.Reviews.Locking.ReviewLockService? _locks;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;
    private readonly BoldIdp.Application.Reviews.Audit.ReviewEventDrain? _drain;

    public OverrideDocumentClassificationCommandHandler(IDocumentRepository documentRepository, BoldIdp.Application.Processing.ISchemaResolver schemaResolver,
        BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource? activePackages = null, BoldIdp.Application.Reviews.Locking.ReviewLockService? locks = null,
        BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null, BoldIdp.Application.Reviews.Audit.ReviewEventDrain? drain = null)
    {
        _locks = locks;
        _reviews = reviews;
        _drain = drain;
        _activePackages = activePackages;
        _documentRepository = documentRepository;
        _schemaResolver = schemaResolver;
    }

    public async Task<DocumentClassificationDto?> Handle(OverrideDocumentClassificationCommand request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return null;
        }

        document.EnsureNotArchived();
        // An approved document may be delivered already, and nothing would continue one that is not in review.
        if (document.Status is DocumentStatus.Completed or DocumentStatus.Rejected or DocumentStatus.Failed or DocumentStatus.Processing)
        {
            throw new DocumentLifecycleException("The type can only be changed while the document is in review.", document.Status, DocumentStatus.Processing);
        }

        // FR-7D.10: resolve against the current enabled packages, custom ones included.
        if (_activePackages is not null) await _activePackages.RefreshAsync(cancellationToken);
        var schema = _schemaResolver.Resolve(request.DocumentType);
        // The resolver answers with the schema for unknown documents when the type has none.
        const string unknown = BoldIdp.Application.Processing.VocabularyNormalizer.Unknown;
        if (!string.Equals(request.DocumentType.Trim(), unknown, StringComparison.OrdinalIgnoreCase) && schema.SchemaName == _schemaResolver.Resolve(unknown).SchemaName)
        {
            throw new FluentValidation.ValidationException($"There is no active schema for the type \"{request.DocumentType.Trim()}\". Pick another type, or activate a schema for it first.");
        }

        if (_locks is null || _reviews is null || _drain is null || document.Status != DocumentStatus.ReviewRequired)
        {
            return await ApplyAsync(document, request, schema, cancellationToken);
        }

        var tenantId = TenantGuard.EnsureTenant(document.TenantId);
        var active = (await _reviews.GetByDocumentIdAsync(tenantId, document.Id, cancellationToken))
            .Where(r => r.ReviewStatus is BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault()
            ?? throw new DocumentLifecycleException("The document has no open review. Reprocess it first, then change the type.", document.Status, DocumentStatus.Processing);

        return await _locks.RunExclusiveAsync(active.TenantId, active.Id, async (review, now) =>
        {
            if (review.ReviewStatus is not (BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview))
            {
                throw new DocumentLifecycleException("The review was finished in the meantime. Refresh the page.", document.Status, DocumentStatus.Processing);
            }

            // Replacing the review drops unsaved corrections, so only the person who holds the lock may do it.
            OlderReviewAddressLock.EnsureNotHeldByAnother([review], request.ViewerId, now);

            // Same order as a schema pick: the review first, then the document, then the event that queues the re-match.
            review.CloseForSchemaPick($"A person changed the type to {request.DocumentType}. The saved text is matched to {schema.SchemaName} again.", now);
            await _reviews.UpdateAsync(review, cancellationToken);
            var dto = await ApplyAsync(document, request, schema, cancellationToken);
            await _drain.DrainAsync(review, BoldIdp.SharedKernel.CorrelationContext.Current is { Length: > 0 } c ? c : Guid.NewGuid().ToString("N"), cancellationToken);
            return dto;
        }, cancellationToken);
    }

    private async Task<DocumentClassificationDto?> ApplyAsync(DocumentContext document, OverrideDocumentClassificationCommand request,
        BoldIdp.Domain.SchemaPackages.SchemaMetadata schema, CancellationToken cancellationToken)
    {
        var overriddenAtUtc = DateTimeOffset.UtcNow;
        var oldDocumentType = document.DocumentType ?? string.Empty;
        var oldSchemaName = document.SchemaName ?? string.Empty;
        document.DocumentType = request.DocumentType;
        document.ClassificationConfidence = 1.0m;
        document.ClassificationSource = nameof(ClassificationSource.ManualOverride);
        document.ClassificationTimestamp = overriddenAtUtc;
        document.SchemaName = document.MatchedSchema = schema.SchemaName;
        document.SchemaVersion = schema.SchemaVersion.ToString();
        document.SchemaSource = schema.SchemaSource.ToString();

        var candidateClasses = DocumentMappingProfile.ResolveCandidateClassificationTypes(document).ToArray();
        var confidence = DocumentMappingProfile.ResolveClassificationConfidence(document);

        document.ClassificationResult = new ClassificationResult(
            document.Id,
            request.DocumentType,
            confidence,
            DocumentMappingProfile.ResolveClassificationModel(document),
            DocumentMappingProfile.ResolveClassificationVersion(document),
            "Overridden",
            candidateClasses)
        {
            ClassifiedAtUtc = overriddenAtUtc,
            AllowOverride = true,
            ClassificationConfidence = 1.0m,
            ClassificationSource = ClassificationSource.ManualOverride,
            MatchedSchema = schema.SchemaName,
            SchemaReview = SchemaReviewReason.PickedByPerson
        };
        if (document.Status != DocumentStatus.Processing && document.CanTransitionTo(DocumentStatus.Processing))
        {
            document.TransitionTo(DocumentStatus.Processing);
        }

        document.CurrentStage = ProcessingStage.ClassificationCompleted;
        document.Progress = DocumentMappingProfile.CalculateProgress(document.CurrentStage);
        document.AddAudit(HistoryEventTypes.ClassificationOverridden, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["reason"] = request.Reason,
            ["oldDocumentType"] = oldDocumentType,
            ["newDocumentType"] = document.DocumentType ?? string.Empty,
            ["oldSchemaName"] = oldSchemaName,
            ["newSchemaName"] = document.SchemaName ?? string.Empty
        });

        await _documentRepository.UpsertAsync(document, cancellationToken);

        return DocumentMappingProfile.ToClassificationDto(document);
    }
}

public sealed class GetDocumentDetailQueryHandler : IRequestHandler<GetDocumentDetailQuery, ApiResponse<DocumentRepositoryDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository _reviewRepository;
    private readonly BoldIdp.Application.Exports.DocumentExportStatuses? _exports;

    public GetDocumentDetailQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository reviewRepository, BoldIdp.Application.Exports.DocumentExportStatuses? exports = null)
    {
        _exports = exports;
        _documentRepository = documentRepository;
        _reviewRepository = reviewRepository;
    }

    public async Task<ApiResponse<DocumentRepositoryDto>> Handle(GetDocumentDetailQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null || !DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return ApiResponse<DocumentRepositoryDto>.Failure($"Document '{request.DocumentId}' was not found.");
        }

        var review = await RepositoryInvestigation.FindReviewAsync(_reviewRepository, document, cancellationToken);
        var dto = DocumentMappingProfile.ToRepositoryDto(document) with { HasReview = review is not null, ReviewId = review?.Id, ReviewStatus = review?.ReviewStatus.ToString(), Export = _exports is null ? null : await _exports.ForAsync(document.Id, cancellationToken) };
        return ApiResponse<DocumentRepositoryDto>.Success(dto);
    }
}

/// <summary>FR-011.5: documents are read by any signed-in user, limited to the schemas any of the caller's roles covers.</summary>
public static class DocumentScope
{
    public static async Task<BoldIdp.Application.Identity.SchemaAccess> ForCallerAsync(BoldIdp.Application.Identity.ICallerSchemaScope? scope, CancellationToken cancellationToken) =>
        scope is null ? BoldIdp.Application.Identity.SchemaAccess.All : await scope.ForAsync(BoldIdp.Application.Identity.PermissionScopes.Any, cancellationToken);

    /// <summary>A document not yet classified has no schema and stays visible, so an uploader can follow it.</summary>
    public static bool Covers(BoldIdp.Application.Identity.SchemaAccess access, DocumentContext document) =>
        string.IsNullOrWhiteSpace(document.SchemaName) || access.Covers(document.SchemaName);

    /// <summary>The documents a limited caller may see; null for a caller without a limit, so that the database can count without loading them.</summary>
    public static async Task<IReadOnlyCollection<DocumentContext>?> LimitedDocumentsAsync(BoldIdp.Application.Identity.ICallerSchemaScope? scope, IDocumentRepository documents, CancellationToken cancellationToken)
    {
        var access = await ForCallerAsync(scope, cancellationToken);
        return access.IsAll ? null : (await documents.GetAllAsync(cancellationToken)).Where(document => Covers(access, document)).ToArray();
    }
}

public sealed class GetDocumentsQueryHandler : IRequestHandler<GetDocumentsQuery, ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;
    private readonly ApplicationExportJobRepository? _exportJobs;
    private readonly IDocumentListStore? _lists;

    public GetDocumentsQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null, ApplicationExportJobRepository? exportJobs = null, IDocumentListStore? lists = null)
    {
        _lists = lists;
        _documentRepository = documentRepository;
        _scope = scope;
        _exportJobs = exportJobs;
    }

    public async Task<ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>> Handle(GetDocumentsQuery request, CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(_scope, cancellationToken);
        var exportStatuses = !string.Equals(request.Stage?.Trim(), nameof(PipelineStage.Export), StringComparison.OrdinalIgnoreCase) || _exportJobs is null
            ? new Dictionary<Guid, List<ExportStatus>>()
            : (await _exportJobs.GetAllAsync(cancellationToken)).GroupBy(job => job.DocumentId).ToDictionary(group => group.Key, group => group.Select(job => job.Status).ToList());
        // A page is chosen from the plain columns, and only its rows are read completely. A confidence filter needs the extracted values.
        var paged = request.Page is > 0 && request.PageSize is > 0;
        var byHeaders = paged && _lists is not null && !request.Confidence.HasValue;
        IEnumerable<DocumentContext> source = byHeaders
            ? await _lists!.GetHeadersAsync(request.From, request.To, null, cancellationToken)
            : await _documentRepository.GetAllAsync(cancellationToken);
        var matches = source
            .Where(document => DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
            .Where(document => DocumentScope.Covers(access, document))
            .Where(document => DocumentInboxSearch.MatchesStatus(document, request.Status))
            .Where(document => string.IsNullOrWhiteSpace(request.Schema) || DocumentInboxSearch.Contains(DocumentMappingProfile.ToRepositoryDto(document).Schema, request.Schema.Trim()))
            .Where(document => string.IsNullOrWhiteSpace(request.Type) || DocumentInboxSearch.Contains(DocumentMappingProfile.ToInboxItemDto(document).DocumentType, request.Type))
            .Where(document => string.IsNullOrWhiteSpace(request.AssignedTo) || string.Equals(document.ReviewAssignment?.AssignedUserId, request.AssignedTo, StringComparison.OrdinalIgnoreCase))
            .Where(document => !request.Confidence.HasValue || DocumentMappingProfile.ToInboxItemDto(document).ExtractionConfidence >= request.Confidence.Value)
            .Where(document => string.IsNullOrWhiteSpace(request.Source) || DocumentInboxSearch.Contains(DocumentMappingProfile.ToInboxItemDto(document).SourceSystem, request.Source))
            .Where(document => string.IsNullOrWhiteSpace(request.Search) || DocumentInboxSearch.MatchesSearch(document, request.Search))
            .Where(document => string.IsNullOrWhiteSpace(request.Stage) || DocumentInboxSearch.MatchesStage(document, request.Stage, exportStatuses.GetValueOrDefault(document.Id) ?? []))
            .Where(document => request.From is null || document.UploadedAtUtc >= request.From)
            .Where(document => request.To is null || document.UploadedAtUtc <= request.To)
            .OrderByDescending(x => x.UploadedAtUtc)
            .ToArray();
        IEnumerable<DocumentContext> documents = matches;

        if (paged)
        {
            documents = documents.Skip((request.Page!.Value - 1) * request.PageSize!.Value).Take(Math.Min(request.PageSize.Value, 200));
        }

        if (byHeaders)
        {
            documents = await _lists!.GetManyAsync(documents.Select(document => document.Id).ToList(), cancellationToken);
        }

        return ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>.Success(documents.Select(DocumentMappingProfile.ToInboxItemDto).ToArray(), totalCount: matches.Length);
    }
}

public sealed class GetDocumentRepositoryQueryHandler : IRequestHandler<GetDocumentRepositoryQuery, ApiResponse<DocumentRepositoryViewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository _reviewRepository;
    private readonly BoldIdp.Application.Exports.DocumentExportStatuses? _exports;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    private readonly IDocumentListStore? _lists;

    public GetDocumentRepositoryQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository reviewRepository, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null, BoldIdp.Application.Exports.DocumentExportStatuses? exports = null, IDocumentListStore? lists = null)
    {
        _lists = lists;
        _exports = exports;
        _documentRepository = documentRepository;
        _reviewRepository = reviewRepository;
        _scope = scope;
    }

    public async Task<ApiResponse<DocumentRepositoryViewDto>> Handle(GetDocumentRepositoryQuery request, CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(_scope, cancellationToken);
        if (request.Page is not null && _lists is not null)
        {
            return ApiResponse<DocumentRepositoryViewDto>.Success(await PageAsync(_lists, request.Page, access, cancellationToken));
        }

        var allDocuments = (await _documentRepository.GetAllAsync(cancellationToken))
            .Where(document => DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
            .Where(document => DocumentScope.Covers(access, document))
            .ToArray();

        var reviews = await RepositoryInvestigation.ReviewIdsByDocumentAsync(_reviewRepository, allDocuments, cancellationToken);
        var exports = _exports is null ? null : await _exports.AllAsync(cancellationToken);
        var documents = allDocuments
            .OrderByDescending(document => document.CreatedAt)
            .Select(document => RepositoryInvestigation.WithReview(DocumentMappingProfile.ToRepositoryDto(document) with { Export = exports?.GetValueOrDefault(document.Id, BoldIdp.Application.Exports.DocumentExportStatuses.None) }, reviews))
            .ToArray();

        var response = new DocumentRepositoryViewDto
        {
            Items = documents,
            TotalCount = documents.Length,
            LastUpdated = allDocuments.Length == 0
                ? null
                : allDocuments.MaxBy(document => document.UpdatedAtUtc)?.UpdatedAtUtc
        };

        return ApiResponse<DocumentRepositoryViewDto>.Success(response);
    }

    private async Task<DocumentRepositoryViewDto> PageAsync(IDocumentListStore lists, DocumentPageRequest request, BoldIdp.Application.Identity.SchemaAccess access, CancellationToken cancellationToken)
    {
        var page = await lists.GetPageAsync(request, access, cancellationToken);
        var exports = _exports is null ? null : await _exports.ForManyAsync(page.Documents.Select(document => document.Id).ToList(), cancellationToken);
        int Count(DocumentListState state) => page.States.GetValueOrDefault(state);

        return new DocumentRepositoryViewDto
        {
            Items = page.Documents.Select(document => RepositoryInvestigation.WithReview(
                DocumentMappingProfile.ToRepositoryDto(document) with { Export = exports?.GetValueOrDefault(document.Id, BoldIdp.Application.Exports.DocumentExportStatuses.None) }, page.Reviews)).ToArray(),
            TotalCount = page.Total,
            LastUpdated = page.Documents.Count == 0 ? null : page.Documents.Max(document => document.UpdatedAtUtc),
            Page = request.Page,
            PageSize = request.PageSize,
            TotalItems = page.Total,
            PageCount = Math.Max(1, (page.Total + request.PageSize - 1) / request.PageSize),
            Metrics = new DocumentListMetricsDto(page.States.Values.Sum(), Count(DocumentListState.Processing), Count(DocumentListState.ReviewRequired), Count(DocumentListState.InReview),
                Count(DocumentListState.Completed), Count(DocumentListState.Rejected), Count(DocumentListState.Failed)),
            ApprovalCounts = new DocumentApprovalCountsDto(page.ApprovedAutomatically + page.ApprovedByReview, page.ApprovedAutomatically, page.ApprovedByReview),
            FilterOptions = new DocumentFilterOptionsDto(page.Types, page.Schemas, page.Sources)
        };
    }
}

public sealed class GetDocumentConfidencesQueryHandler(IDocumentListStore lists, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    : IRequestHandler<GetDocumentConfidencesQuery, ApiResponse<IReadOnlyList<DocumentConfidenceDto>>>
{
    public async Task<ApiResponse<IReadOnlyList<DocumentConfidenceDto>>> Handle(GetDocumentConfidencesQuery request, CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(scope, cancellationToken);
        var documents = await lists.GetManyAsync(request.DocumentIds.Distinct().Take(GetDocumentConfidencesQuery.MaxIds).ToList(), cancellationToken);
        return ApiResponse<IReadOnlyList<DocumentConfidenceDto>>.Success(documents.Where(document => DocumentScope.Covers(access, document))
            .Select(DocumentMappingProfile.ToRepositoryDto)
            .Select(document => new DocumentConfidenceDto(document.DocumentId, document.DisplayFileName, document.ClassificationConfidence, document.Confidence)).ToArray());
    }
}

public sealed class GetHomeDocumentsQueryHandler(IDocumentListStore lists, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    : IRequestHandler<GetHomeDocumentsQuery, ApiResponse<HomeDocumentsDto>>
{
    /// <summary>As many as the home page shows of each kind.</summary>
    private const int PerStatus = 10;

    public async Task<ApiResponse<HomeDocumentsDto>> Handle(GetHomeDocumentsQuery request, CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(scope, cancellationToken);
        var documents = new List<DocumentContext>();
        foreach (var status in new[] { DocumentStatus.ReviewRequired, DocumentStatus.Failed, DocumentStatus.Processing, DocumentStatus.Uploaded })
        {
            documents.AddRange(await lists.GetNewestAsync(status, PerStatus, access, cancellationToken));
        }

        var days = Math.Clamp(request.Days, 1, 31);
        var first = request.FirstDay ?? new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1 - days), TimeSpan.Zero);
        var counts = await lists.CountPerDayAsync(Enumerable.Range(0, days).Select(day => first.AddDays(day)).ToList(), access, cancellationToken);
        return ApiResponse<HomeDocumentsDto>.Success(new HomeDocumentsDto(documents.Select(DocumentMappingProfile.ToInboxItemDto).ToArray(), counts));
    }
}

public sealed class GetRecentDocumentsQueryHandler : IRequestHandler<GetRecentDocumentsQuery, ApiResponse<DocumentRepositoryViewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository _reviewRepository;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;
    private readonly IDocumentListStore? _lists;

    public GetRecentDocumentsQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository reviewRepository, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null, IDocumentListStore? lists = null)
    {
        _documentRepository = documentRepository;
        _reviewRepository = reviewRepository;
        _scope = scope;
        _lists = lists;
    }

    public async Task<ApiResponse<DocumentRepositoryViewDto>> Handle(GetRecentDocumentsQuery request, CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(_scope, cancellationToken);
        var allDocuments = (_lists is null ? await _documentRepository.GetAllAsync(cancellationToken) : await _lists.GetHeadersAsync(null, null, null, cancellationToken))
            .Where(document => DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
            .Where(document => DocumentScope.Covers(access, document))
            .OrderByDescending(document => document.CreatedAt)
            .ToArray();

        IReadOnlyCollection<DocumentContext> recent = allDocuments.Take(Math.Max(request.Limit, 0)).ToArray();
        if (_lists is not null) recent = await _lists.GetManyAsync(recent.Select(document => document.Id).ToList(), cancellationToken);
        var reviews = await RepositoryInvestigation.ReviewIdsByDocumentAsync(_reviewRepository, recent, cancellationToken);
        var documents = recent
            .Select(document => RepositoryInvestigation.WithReview(DocumentMappingProfile.ToRepositoryDto(document), reviews))
            .ToArray();

        var response = new DocumentRepositoryViewDto
        {
            Items = documents,
            TotalCount = allDocuments.Length,
            LastUpdated = allDocuments.Length == 0
                ? null
                : allDocuments.MaxBy(document => document.UpdatedAtUtc)?.UpdatedAtUtc
        };

        return ApiResponse<DocumentRepositoryViewDto>.Success(response);
    }
}

/// <summary>Returns the OCR text that processing saved. It never runs OCR itself and never changes the document.</summary>
public sealed class GetDocumentOcrQueryHandler : IRequestHandler<GetDocumentOcrQuery, ApiResponse<OcrResultResponse>>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentOcrQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<ApiResponse<OcrResultResponse>> Handle(GetDocumentOcrQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null || !DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return ApiResponse<OcrResultResponse>.Failure($"Document '{request.DocumentId}' was not found.");
        }

        document.EnsureNotArchived();
        if (document.OcrResult is null)
        {
            return ApiResponse<OcrResultResponse>.Failure("OCR is not available for this document.",
                "No OCR text is saved for this document. A PDF that already contains text does not need OCR.");
        }

        return ApiResponse<OcrResultResponse>.Success(DocumentMappingProfile.ToOcrResponse(document.OcrResult));
    }
}

public sealed class GetDocumentExtractionQueryHandler : IRequestHandler<GetDocumentExtractionQuery, DocumentExtractionDto?>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly IDocumentExtractionRepository _extractionRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;

    public GetDocumentExtractionQueryHandler(IDocumentRepository documentRepository, IDocumentExtractionRepository extractionRepository,
        BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null, BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null)
    {
        _documentRepository = documentRepository;
        _extractionRepository = extractionRepository;
        _reviews = reviews;
        _packages = packages;
        _versions = versions;
    }

    // The document view mirrors review: nothing until a review exists, then only the fields the schema places (same scope as review),
    // laid out like review (schema path and table row), so a table has the same rows in both.
    // A finished document with no active review (approved automatically, so no review was created, or reprocessed and approved after its
    // earlier reviews were replaced) is shown with its own schema by the same rules, instead of nothing or a replaced review's schema.
    // Review: the current review, whose approved values and order of fields win over the extraction's.
    private sealed record ViewScope(IReadOnlySet<Guid>? Visible, BoldIdp.Domain.SchemaPackages.SchemaDefinition? Schema, BoldIdp.Domain.Reviews.Review? Review = null);

    // Once a person approved the document, only what they approved is shown. Before that the extracted values are, in the order of the
    // review: an extraction stored before the order was recorded has none of its own, and the review was saved in the right order.
    private static DocumentExtraction? AsReviewed(DocumentContext document, DocumentExtraction? extraction, BoldIdp.Domain.Reviews.Review? review)
    {
        if (review is null) return extraction;
        if (review is { ReviewStatus: BoldIdp.Domain.Reviews.ReviewStatus.Approved, ApprovedData: { } approved })
        {
            // A review keeps confidence as 0 to 1, an extraction as 0 to 100.
            var fields = approved.Fields.ToList();
            foreach (var field in fields) field.Confidence = BoldIdp.Application.Reviews.Contracts.ConfidenceScale.ToPercent(field.Confidence);
            return With(extraction ?? ExtractionPersistenceMapper.ToDocumentExtraction(document), fields);
        }

        if (extraction is null) return null;
        var order = review.OriginalFields.Select((f, i) => (f.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return With(extraction, extraction.Fields.OrderBy(f => order.GetValueOrDefault(f.Id, int.MaxValue)).ToList());
    }

    private static DocumentExtraction With(DocumentExtraction source, List<DocumentExtractionField> fields) =>
        new(source.DocumentId, source.DocumentType, source.ExtractionEngine, source.ExtractionVersion, source.OverallConfidence, source.ExtractedAtUtc, fields, source.NativeMetadata, source.RawPayload)
        {
            Id = source.Id,
            ResultMetadata = source.ResultMetadata,
        };

    private static bool IsFinished(DocumentStatus status) =>
        status is DocumentStatus.Completed or DocumentStatus.Ready or DocumentStatus.Archived;

    private async Task<ViewScope> ScopeAsync(DocumentContext document, DocumentExtraction? extraction, CancellationToken ct)
    {
        if (_reviews is null) return new ViewScope(null, null);
        // The current review: after a reprocess the replaced (superseded) reviews are older, so the newest one is the one to mirror.
        var reviews = await _reviews.GetByDocumentIdAsync(document.TenantId, document.Id, ct);
        var active = reviews.Where(r => r.ReviewStatus != BoldIdp.Domain.Reviews.ReviewStatus.Superseded).OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        if (active is null && extraction is not null && IsFinished(document.Status) && !string.IsNullOrWhiteSpace(document.SchemaName))
        {
            var own = await BoldIdp.Application.Reviews.Workspace.ReviewScope.FindPackageAsync(_packages, document.SchemaName, ct);
            if (own is not null)
            {
                var fields = extraction.Fields.ToList();
                var ownScope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(own, fields, fields);
                return new ViewScope(ownScope?.Visible, own.Schema);
            }
        }

        var review = active ?? reviews.OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        if (review is null) return new ViewScope(new HashSet<Guid>(), null);
        var package = await BoldIdp.Application.Reviews.Workspace.ReviewPackages.ResolveAsync(_versions, _packages, review, ct);
        var scope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(package, review.GetEffectiveFields(), review.OriginalFields);
        return new ViewScope(scope?.Visible, package?.Schema, active);
    }

    private static DocumentExtractionDto WithPlacement(DocumentExtractionDto dto, BoldIdp.Domain.SchemaPackages.SchemaDefinition? schema)
    {
        if (schema is null || dto.Fields.Count == 0) return dto;
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(dto.Fields.Select(f => f.FieldName).ToList(), schema);
        return dto with { Fields = dto.Fields.Select((f, i) => f with { SchemaPath = placements[i].SchemaPath, RowIndex = placements[i].RowIndex }).ToList() };
    }

    public async Task<DocumentExtractionDto?> Handle(GetDocumentExtractionQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return null;
        }

        var extraction = await _extractionRepository.GetByDocumentIdAsync(document.Id, cancellationToken);
        if (extraction is null)
        {
            if (document.ExtractionResult is null) return null;
            var pending = await ScopeAsync(document, null, cancellationToken);
            return WithPlacement(DocumentMappingProfile.ToExtractionDto(document, AsReviewed(document, null, pending.Review), pending.Visible), pending.Schema);
        }

        var scope = await ScopeAsync(document, extraction, cancellationToken);
        document.ExtractionResult ??= ExtractionPersistenceMapper.ToExtractionResult(extraction);
        document.AddAudit(HistoryEventTypes.ExtractionViewed, request.ViewerId);

        await _documentRepository.UpsertAsync(document, cancellationToken);

        return WithPlacement(DocumentMappingProfile.ToExtractionDto(document, AsReviewed(document, extraction, scope.Review), scope.Visible), scope.Schema);
    }
}

public sealed record DocumentViewerContentResult
{
    public bool Found { get; init; }

    public bool Forbidden { get; init; }

    public Stream ContentStream { get; init; } = Stream.Null;

    public string ContentType { get; init; } = "application/octet-stream";

    public string FileName { get; init; } = string.Empty;

    public string AuditAction { get; init; } = string.Empty;
}

public sealed record DocumentViewerAccessResult<T>
{
    public bool Found { get; init; }

    public bool Forbidden { get; init; }

    public bool Conflict { get; init; }

    public T? Data { get; init; }
}

public sealed class GetDocumentContentQueryHandler : IRequestHandler<GetDocumentContentQuery, DocumentViewerContentResult?>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly IDocumentStorageService _documentStorageService;
    private readonly BoldIdp.Application.Abstractions.Viewer.IViewerPdfConverter? _viewerPdfConverter;

    public GetDocumentContentQueryHandler(
        IDocumentRepository documentRepository,
        IDocumentStorageService documentStorageService,
        BoldIdp.Application.Abstractions.Viewer.IViewerPdfConverter? viewerPdfConverter = null)
    {
        _documentRepository = documentRepository;
        _documentStorageService = documentStorageService;
        _viewerPdfConverter = viewerPdfConverter;
    }

    public async Task<DocumentViewerContentResult?> Handle(GetDocumentContentQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerContentResult { Found = true, Forbidden = true };
        }

        if (string.IsNullOrWhiteSpace(document.StoragePath) && document.ContentBytes.Length == 0)
        {
            return null;
        }

        var auditAction = request.Download ? "DocumentDownloaded" : "DocumentViewed";
        document.AddAudit(auditAction, request.ViewerId);
        await _documentRepository.UpsertAsync(document, cancellationToken);

        var fileStream = await _documentStorageService.OpenReadAsync(document.Id, cancellationToken)
            ?? new MemoryStream(document.ContentBytes, writable: false);

        // The viewer only renders PDF bytes. For viewing (not download) an image is served as a converted PDF from this same
        // endpoint; the original stays available through download. If conversion is not possible the original is served.
        if (!request.Download
            && _viewerPdfConverter is not null
            && BoldIdp.Application.Abstractions.Viewer.ViewerPdfContent.RequiresConversion(document.ContentType))
        {
            using var buffer = new MemoryStream();
            await using (fileStream)
            {
                // Not tied to the request token: if the viewer aborts its first request, finishing the copy and conversion
                // still warms the converter cache so the viewer's immediate retry is served instantly.
                await fileStream.CopyToAsync(buffer, CancellationToken.None);
            }

            var bytes = buffer.ToArray();
            var pdf = _viewerPdfConverter.TryConvert(document.Id, bytes, document.ContentType);
            if (pdf is not null)
            {
                return new DocumentViewerContentResult
                {
                    Found = true,
                    ContentStream = new MemoryStream(pdf.PdfBytes, writable: false),
                    ContentType = "application/pdf",
                    FileName = Path.ChangeExtension(document.DisplayFileName, ".pdf"),
                    AuditAction = auditAction
                };
            }

            fileStream = new MemoryStream(bytes, writable: false);
        }

        return new DocumentViewerContentResult
        {
            Found = true,
            ContentStream = fileStream,
            ContentType = string.IsNullOrWhiteSpace(document.ContentType) ? "application/octet-stream" : document.ContentType,
            FileName = request.Download ? document.OriginalFileName : document.DisplayFileName,
            AuditAction = auditAction
        };
    }
}

public sealed class GetDocumentContentInfoQueryHandler : IRequestHandler<GetDocumentContentInfoQuery, DocumentViewerAccessResult<DocumentContentInfoDto>>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentContentInfoQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<DocumentViewerAccessResult<DocumentContentInfoDto>> Handle(GetDocumentContentInfoQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentContentInfoDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentContentInfoDto> { Found = true, Forbidden = true };
        }

        return new DocumentViewerAccessResult<DocumentContentInfoDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToContentInfoDto(document, request.CanDownload)
        };
    }
}

public sealed class GetDocumentViewerMetadataQueryHandler : IRequestHandler<GetDocumentViewerMetadataQuery, DocumentViewerAccessResult<DocumentViewerMetadataDto>>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentViewerMetadataQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<DocumentViewerAccessResult<DocumentViewerMetadataDto>> Handle(GetDocumentViewerMetadataQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentViewerMetadataDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentViewerMetadataDto> { Found = true, Forbidden = true };
        }

        return new DocumentViewerAccessResult<DocumentViewerMetadataDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToViewerMetadataDto(document, request.CanDownload)
        };
    }
}

public sealed class GetDocumentViewerWorkspaceQueryHandler : IRequestHandler<GetDocumentViewerWorkspaceQuery, DocumentViewerAccessResult<DocumentViewerWorkspaceDto>>
{
    private readonly IDocumentRepository _documentRepository;

    private readonly BoldIdp.Application.Exports.DocumentExportStatuses? _exports;

    public GetDocumentViewerWorkspaceQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Exports.DocumentExportStatuses? exports = null)
    {
        _exports = exports;
        _documentRepository = documentRepository;
    }

    public async Task<DocumentViewerAccessResult<DocumentViewerWorkspaceDto>> Handle(GetDocumentViewerWorkspaceQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentViewerWorkspaceDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentViewerWorkspaceDto> { Found = true, Forbidden = true };
        }

        var workspace = DocumentMappingProfile.ToViewerWorkspaceDto(document, request.CanDownload);
        if (_exports is not null) workspace = workspace with { Metadata = workspace.Metadata with { Export = await _exports.ForAsync(document.Id, cancellationToken) } };
        return new DocumentViewerAccessResult<DocumentViewerWorkspaceDto> { Found = true, Data = workspace };
    }
}

public sealed class GetDocumentReviewQueryHandler : IRequestHandler<GetDocumentReviewQuery, DocumentViewerAccessResult<DocumentReviewDto>>
{
    private readonly IDocumentRepository _documentRepository;

    public GetDocumentReviewQueryHandler(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewDto>> Handle(GetDocumentReviewQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentReviewDto> { Found = true, Forbidden = true };
        }

        if (document.Status != DocumentStatus.Archived)
        {
            DocumentReviewWorkflow.PrepareWorkspace(document, request.ViewerId);
            document.AddAudit(HistoryEventTypes.DocumentReviewOpened, request.ViewerId);
            await _documentRepository.UpsertAsync(document, cancellationToken);
        }

        return new DocumentViewerAccessResult<DocumentReviewDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewDto(document)
        };
    }
}

public sealed class GetDocumentReviewWorkspaceQueryHandler : IRequestHandler<GetDocumentReviewWorkspaceQuery, DocumentViewerAccessResult<DocumentReviewWorkspaceDto>>
{
    private readonly IReviewWorkspaceService _reviewWorkspaceService;

    public GetDocumentReviewWorkspaceQueryHandler(IReviewWorkspaceService reviewWorkspaceService)
    {
        _reviewWorkspaceService = reviewWorkspaceService;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewWorkspaceDto>> Handle(GetDocumentReviewWorkspaceQuery request, CancellationToken cancellationToken)
    {
        return await _reviewWorkspaceService.BuildAsync(request, cancellationToken);
    }
}

/// <summary>
/// The older addresses under /documents/{id}/review (fields, save, reject), the change of the document type and reprocessing work on the document and carry no lock session. They must not
/// go around the review lock: while another user holds it, they are refused with 423 like the /reviews addresses.
/// </summary>
internal static class OlderReviewAddressLock
{
    public static async Task EnsureNotHeldByAnotherAsync(BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews, DocumentContext document, string? userId, CancellationToken cancellationToken)
    {
        if (reviews is null)
        {
            return;
        }

        EnsureNotHeldByAnother(await reviews.GetByDocumentIdAsync(document.TenantId, document.Id, cancellationToken), userId, DateTime.UtcNow);
    }

    public static void EnsureNotHeldByAnother(IEnumerable<BoldIdp.Domain.Reviews.Review> reviews, string? userId, DateTime now)
    {
        var caller = Guid.TryParse(userId, out var id) ? id : Guid.Empty;
        var held = reviews
            .Where(r => !r.IsTerminal)
            .Select(r => r.Lock)
            .FirstOrDefault(l => l is not null && !l.IsExpired(now) && !l.IsInactive(now, BoldIdp.Domain.Reviews.Review.DefaultInactivityTimeout) && l.LockedBy != caller);
        if (held is not null)
        {
            throw new BoldIdp.Domain.Reviews.ReviewDomainException(BoldIdp.Domain.Reviews.ReviewFailureKind.LockNotHeld, "This review is being edited by another user.",
                held.LockedBy, held.ExpiresAt, lockReason: BoldIdp.Domain.Reviews.ReviewLockReasons.HeldByOther);
        }
    }
}

public sealed class UpdateDocumentReviewFieldsCommandHandler : IRequestHandler<UpdateDocumentReviewFieldsCommand, DocumentViewerAccessResult<DocumentReviewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;

    public UpdateDocumentReviewFieldsCommandHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null)
    {
        _documentRepository = documentRepository;
        _reviews = reviews;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewDto>> Handle(UpdateDocumentReviewFieldsCommand request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentReviewDto> { Found = true, Forbidden = true };
        }

        await OlderReviewAddressLock.EnsureNotHeldByAnotherAsync(_reviews, document, request.ReviewerId, cancellationToken);
        DocumentReviewWorkflow.PrepareWorkspace(document, request.ReviewerId);
        DocumentReviewWorkflow.ApplyFieldUpdates(document, request.Fields);
        document.ReviewAssignment!.ReviewStatus = ReviewStatus.InReview;
        document.ReviewSavedAtUtc = DateTimeOffset.UtcNow;
        document.AddAudit(HistoryEventTypes.ReviewFieldsUpdated, request.ReviewerId);

        await _documentRepository.UpsertAsync(document, cancellationToken);

        return new DocumentViewerAccessResult<DocumentReviewDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewDto(document)
        };
    }
}

public sealed class SaveDocumentReviewDraftCommandHandler : IRequestHandler<SaveDocumentReviewDraftCommand, DocumentViewerAccessResult<DocumentReviewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;

    public SaveDocumentReviewDraftCommandHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null)
    {
        _documentRepository = documentRepository;
        _reviews = reviews;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewDto>> Handle(SaveDocumentReviewDraftCommand request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentReviewDto> { Found = true, Forbidden = true };
        }

        await OlderReviewAddressLock.EnsureNotHeldByAnotherAsync(_reviews, document, request.ReviewerId, cancellationToken);
        DocumentReviewWorkflow.PrepareWorkspace(document, request.ReviewerId);
        DocumentReviewWorkflow.AppendComments(document, request.Comments);
        document.ReviewAssignment!.ReviewStatus = ReviewStatus.Saved;
        document.ReviewSavedAtUtc = DateTimeOffset.UtcNow;
        document.AddAudit(HistoryEventTypes.ReviewDraftSaved, request.ReviewerId);

        await _documentRepository.UpsertAsync(document, cancellationToken);

        return new DocumentViewerAccessResult<DocumentReviewDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewDto(document)
        };
    }
}

/// <summary>
/// The older approve address: approves the document's open review with the same command as POST /reviews/{id}/approve, so the lock, the
/// row version, unconfirmed values and failing rules are checked in one place. It never completes a document by itself.
/// </summary>
public sealed class ApproveDocumentReviewCommandHandler : IRequestHandler<ApproveDocumentReviewCommand, DocumentViewerAccessResult<DocumentReviewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;
    private readonly ISender? _sender;

    public ApproveDocumentReviewCommandHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null, ISender? sender = null)
    {
        _documentRepository = documentRepository;
        _reviews = reviews;
        _sender = sender;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewDto>> Handle(ApproveDocumentReviewCommand request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentReviewDto> { Found = true, Forbidden = true };
        }

        document.EnsureNotArchived();
        var open = _reviews is null ? null
            : (await _reviews.GetByDocumentIdAsync(document.TenantId, document.Id, cancellationToken))
                .FirstOrDefault(r => r.ReviewStatus is BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview);
        if (open is null || _sender is null || request.Approval is null)
        {
            throw new BoldIdp.Domain.Reviews.ReviewDomainException(BoldIdp.Domain.Reviews.ReviewFailureKind.InvalidTransition, "This document has no open review to approve.");
        }

        await _sender.Send(request.Approval with { ReviewId = open.Id }, cancellationToken);
        document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken) ?? document;

        return new DocumentViewerAccessResult<DocumentReviewDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewDto(document)
        };
    }
}

public sealed class RejectDocumentReviewCommandHandler : IRequestHandler<RejectDocumentReviewCommand, DocumentViewerAccessResult<DocumentReviewDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewRepository? _reviews;

    public RejectDocumentReviewCommandHandler(IDocumentRepository documentRepository, BoldIdp.Application.Abstractions.Repositories.IReviewRepository? reviews = null)
    {
        _documentRepository = documentRepository;
        _reviews = reviews;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewDto>> Handle(RejectDocumentReviewCommand request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return new DocumentViewerAccessResult<DocumentReviewDto> { Found = true, Forbidden = true };
        }

        await OlderReviewAddressLock.EnsureNotHeldByAnotherAsync(_reviews, document, request.ReviewerId, cancellationToken);
        DocumentReviewWorkflow.PrepareWorkspace(document, request.ReviewerId);
        DocumentReviewWorkflow.AppendComments(document, request.Comments);
        document.ReviewAssignment!.ReviewStatus = ReviewStatus.Rejected;
        document.ReviewCompletedAtUtc = DateTimeOffset.UtcNow;
        document.RejectionReason = request.Reason;
        if (document.CanTransitionTo(DocumentStatus.Rejected))
        {
            document.TransitionTo(DocumentStatus.Rejected);
        }

        document.CurrentStage = ProcessingStage.Rejected;
        document.Progress = DocumentMappingProfile.CalculateProgress(document.CurrentStage);
        document.AddAudit(HistoryEventTypes.ReviewRejected, request.ReviewerId, metadata: new Dictionary<string, string> { ["reason"] = request.Reason ?? string.Empty });

        await _documentRepository.UpsertAsync(document, cancellationToken);

        return new DocumentViewerAccessResult<DocumentReviewDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewDto(document)
        };
    }
}

public sealed class GetDashboardQueryHandler : IRequestHandler<GetDashboardQuery, ApiResponse<DashboardResponse>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    public GetDashboardQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _documentRepository = documentRepository;
        _scope = scope;
    }

    public async Task<ApiResponse<DashboardResponse>> Handle(GetDashboardQuery request, CancellationToken cancellationToken)
    {
        const int recentLimit = 10;
        var visible = await DocumentScope.LimitedDocumentsAsync(_scope, _documentRepository, cancellationToken);
        var counts = visible is null ? await _documentRepository.CountAsync(cancellationToken) : DocumentCounts.Of(visible);
        var recent = visible is null
            ? await _documentRepository.GetRecentAsync(recentLimit, cancellationToken)
            : visible.OrderByDescending(document => document.UploadedAtUtc).Take(recentLimit).ToArray();

        var dashboard = new DashboardResponse
        {
            TotalDocuments = counts.Total,
            UploadedDocuments = counts.Status(DocumentStatus.Uploaded),
            OcrCompletedDocuments = counts.Stage(ProcessingStage.OCRCompleted),
            ExtractionCompletedDocuments = counts.Stage(ProcessingStage.ExtractionCompleted),
            FailedDocuments = counts.Status(DocumentStatus.Failed),
            RecentDocuments = recent.Select(DocumentMappingProfile.ToSummaryDto).ToArray()
        };

        return ApiResponse<DashboardResponse>.Success(dashboard);
    }
}

public sealed class GetDocumentDashboardSummaryQueryHandler : IRequestHandler<GetDocumentDashboardSummaryQuery, ApiResponse<DocumentDashboardSummaryDto>>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    public GetDocumentDashboardSummaryQueryHandler(IDocumentRepository documentRepository, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _documentRepository = documentRepository;
        _scope = scope;
    }

    public async Task<ApiResponse<DocumentDashboardSummaryDto>> Handle(GetDocumentDashboardSummaryQuery request, CancellationToken cancellationToken)
    {
        // TEMPORARY: single-tenant mode, so every document counts (DocumentViewerSecurity.HasTenantAccess is always true).
        // Remove when SDK-015 Multi-Tenant Framework is implemented: counts must then be scoped to request.TenantId.
        var visible = await DocumentScope.LimitedDocumentsAsync(_scope, _documentRepository, cancellationToken);
        var counts = visible is null ? await _documentRepository.CountAsync(cancellationToken) : DocumentCounts.Of(visible);

        // Business status buckets, as DocumentMappingProfile.ResolveBusinessStatus defines them (Uploaded and Processing are both "Processing").
        var summary = new DocumentDashboardSummaryDto
        {
            Total = counts.Total,
            Processing = counts.Status(DocumentStatus.Uploaded) + counts.Status(DocumentStatus.Processing),
            NeedsReview = counts.Status(DocumentStatus.ReviewRequired),
            ReviewRequired = counts.Status(DocumentStatus.ReviewRequired),
            Ready = counts.Status(DocumentStatus.Ready),
            Completed = counts.Status(DocumentStatus.Completed),
            Failed = counts.Status(DocumentStatus.Failed),
            Archived = counts.Status(DocumentStatus.Archived),
            Rejected = counts.Status(DocumentStatus.Rejected)
        };

        // S-00DS Phase 12: the buckets partition all documents; a mismatch signals a status outside the canonical set.
        if (summary.Processing + summary.NeedsReview + summary.Ready + summary.Completed + summary.Failed + summary.Archived + summary.Rejected != summary.Total)
        {
            System.Diagnostics.Trace.TraceWarning("Repository count mismatch: buckets do not sum to Total={0}", summary.Total);
        }

        return ApiResponse<DocumentDashboardSummaryDto>.Success(summary);
    }
}

internal static class DocumentRegistrationNamingStrategy
{
    public static string BuildDisplayFileName(string originalFileName, int version)
    {
        if (version <= 1)
        {
            return originalFileName;
        }

        var extension = Path.GetExtension(originalFileName);
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(originalFileName);
        return $"{nameWithoutExtension} ({version}){extension}";
    }

    public static string ResolveCreatedBy(UploadDocumentRequest request)
    {
        if (request.UserId.HasValue)
        {
            return request.UserId.Value.ToString();
        }

        if (!string.IsNullOrWhiteSpace(request.SourceSystem))
        {
            return request.SourceSystem;
        }

        return "System";
    }
}

internal static class DocumentViewerSecurity
{
    public static bool HasTenantAccess(DocumentContext document, Guid? tenantId)
    {
        // TEMPORARY: single-tenant mode, every document belongs to the default tenant. Remove when SDK-015 Multi-Tenant Framework is implemented.
        return true;
    }
}

internal static class DocumentReviewWorkflow
{
    public static void PrepareWorkspace(DocumentContext document, string? reviewerId)
    {
        document.EnsureNotArchived();
        // Review state and CurrentStage never write Document.Status (S005R FR-2, FR-3).
        document.CurrentStage = ProcessingStage.InReview;
        document.Progress = DocumentMappingProfile.CalculateProgress(document.CurrentStage);
        document.ReviewFields = DocumentMappingProfile.BuildReviewFieldEntities(document);
        document.ReviewAssignment ??= new DocumentReviewAssignment
        {
            DocumentId = document.Id,
            AssignedUserId = reviewerId ?? document.CreatedBy,
            AssignedDate = DateTimeOffset.UtcNow,
            DueDate = DateTimeOffset.UtcNow.AddDays(3),
            Priority = 1,
            ReviewStatus = ReviewStatus.Pending
        };

        if (string.IsNullOrWhiteSpace(document.ReviewAssignment.AssignedUserId))
        {
            document.ReviewAssignment.AssignedUserId = reviewerId ?? document.CreatedBy;
        }

        document.ReviewAssignment.ReviewStatus = ReviewStatus.InReview;
        document.ReviewStartedAtUtc ??= DateTimeOffset.UtcNow;
        document.ReviewAssignment.AssignedDate = document.ReviewAssignment.AssignedDate == default
            ? DateTimeOffset.UtcNow
            : document.ReviewAssignment.AssignedDate;
    }

    public static void ApplyFieldUpdates(DocumentContext document, IReadOnlyCollection<ReviewFieldUpdateRequest> updates)
    {
        var fields = document.ReviewFields.Count > 0
            ? document.ReviewFields
            : DocumentMappingProfile.BuildReviewFieldEntities(document);

        foreach (var update in updates)
        {
            var existing = fields.FirstOrDefault(field => string.Equals(field.FieldName, update.FieldName, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new ReviewField
                {
                    FieldName = update.FieldName,
                    OriginalValue = string.Empty,
                    CurrentValue = update.CurrentValue,
                    Confidence = 0m,
                    IsModified = true,
                    ValidationStatus = update.ValidationStatus ?? "Updated",
                    ValidationMessage = update.ValidationMessage ?? "Field updated during review"
                };
                fields.Add(existing);
                continue;
            }

            existing.CurrentValue = update.CurrentValue;
            existing.IsModified = !string.Equals(existing.OriginalValue, update.CurrentValue, StringComparison.Ordinal);
            existing.ValidationStatus = update.ValidationStatus ?? existing.ValidationStatus;
            existing.ValidationMessage = update.ValidationMessage ?? existing.ValidationMessage;
        }

        document.ReviewFields = fields;
    }

    public static void AppendComments(DocumentContext document, string? comments)
    {
        if (string.IsNullOrWhiteSpace(comments))
        {
            return;
        }

        document.ReviewComments = string.IsNullOrWhiteSpace(document.ReviewComments)
            ? comments.Trim()
            : $"{document.ReviewComments}{Environment.NewLine}{comments.Trim()}";
    }
}

internal static class DocumentInboxSearch
{
    public static bool MatchesStatus(DocumentContext document, string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return true;
        }

        var wanted = status.Trim().Replace(" ", string.Empty);
        return wanted.ToLowerInvariant() switch
        {
            "reviewrequired" or "needsreview" => document.Status == DocumentStatus.ReviewRequired,
            "ready" => document.Status == DocumentStatus.Ready,
            "completed" or "approved" => document.Status == DocumentStatus.Completed,
            "failed" => document.Status == DocumentStatus.Failed,
            "archived" => document.Status == DocumentStatus.Archived,
            "rejected" => document.Status == DocumentStatus.Rejected,
            "processing" => document.Status is DocumentStatus.Processing or DocumentStatus.Uploaded,
            _ => string.Equals(document.Status.ToString(), wanted, StringComparison.OrdinalIgnoreCase)
        };
    }

    /// <summary>The Home/Monitor pipeline stage (Ingest, OCR, Classify, Extract, Validate, Review), ST-011.</summary>
    public static bool MatchesStage(DocumentContext document, string stage, IReadOnlyCollection<ExportStatus> exportJobs)
    {
        if (string.Equals(stage.Trim(), nameof(PipelineStage.Export), StringComparison.OrdinalIgnoreCase))
        {
            return BoldIdp.Application.Monitoring.MetricDefinitions.IsInExport(exportJobs);
        }

        return BoldIdp.Application.Monitoring.MetricDefinitions.StageOf(document.Status, document.CurrentStage) is { } current
            && string.Equals(current.ToString(), stage.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesSearch(DocumentContext document, string searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            return true;
        }

        var normalized = searchTerm.Trim();
        var inboxItem = DocumentMappingProfile.ToInboxItemDto(document);

        return Contains(document.Id.ToString(), normalized)
            || Contains(document.DisplayFileName, normalized)
            || Contains(document.OriginalFileName, normalized)
            || Contains(inboxItem.DocumentType, normalized)
            || Contains(inboxItem.BusinessStatus, normalized)
            || Contains(inboxItem.SourceSystem, normalized)
            || Contains(document.CreatedBy, normalized)
            || Contains(document.ReviewAssignment?.AssignedUserId, normalized);
    }

    public static bool Contains(string? value, string searchTerm)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);
    }
}
