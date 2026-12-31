using BoldIdp.Application.MappingProfiles;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Documents;

public sealed record ReviewWorkspaceAccessContext(
    string? ViewerId,
    Guid? TenantId,
    bool CanView,
    bool CanDownload,
    bool CanReview,
    bool CanApprove,
    bool CanReject,
    bool CanEditFields);

public sealed record GetDocumentReviewWorkspaceQuery(
    Guid DocumentId,
    string? ViewerId = null,
    Guid? TenantId = null,
    bool CanView = false,
    bool CanDownload = true,
    bool CanReview = false,
    bool CanApprove = false,
    bool CanReject = false,
    bool CanEditFields = false) : IRequest<DocumentViewerAccessResult<DocumentReviewWorkspaceDto>>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public interface IReviewWorkspaceService
{
    Task<DocumentViewerAccessResult<DocumentReviewWorkspaceDto>> BuildAsync(GetDocumentReviewWorkspaceQuery request, CancellationToken cancellationToken = default);
}

public sealed class ReviewWorkspaceService : IReviewWorkspaceService
{
    private readonly IDocumentRepository _documentRepository;
    private readonly IDocumentExtractionRepository _extractionRepository;
    private readonly ILogger<ReviewWorkspaceService> _logger;

    public ReviewWorkspaceService(
        IDocumentRepository documentRepository,
        IDocumentExtractionRepository extractionRepository,
        ILogger<ReviewWorkspaceService> logger)
    {
        _documentRepository = documentRepository;
        _extractionRepository = extractionRepository;
        _logger = logger;
    }

    public async Task<DocumentViewerAccessResult<DocumentReviewWorkspaceDto>> BuildAsync(GetDocumentReviewWorkspaceQuery request, CancellationToken cancellationToken = default)
    {
        var document = await _documentRepository.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto>();
        }

        if (!DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            document.AddAudit("WorkspaceAccessDenied", request.ViewerId);
            await _documentRepository.UpsertAsync(document, cancellationToken);
            _logger.LogWarning(
                "Review workspace access denied for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
                document.Id,
                document.Status,
                document.CurrentStage);
            return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto> { Found = true, Forbidden = true };
        }

        if (!ReviewWorkspaceSecurity.CanOpenWorkspace(request, document))
        {
            document.AddAudit("WorkspaceAccessDenied", request.ViewerId);
            await _documentRepository.UpsertAsync(document, cancellationToken);
            _logger.LogWarning(
                "Review workspace blocked for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
                document.Id,
                document.Status,
                document.CurrentStage);
            return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto> { Found = true, Forbidden = true };
        }

        if (ReviewWorkspaceValidation.IsCorrupted(document))
        {
            document.AddAudit("WorkspaceAccessDenied", request.ViewerId);
            await _documentRepository.UpsertAsync(document, cancellationToken);
            _logger.LogWarning(
                "Review workspace conflict for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
                document.Id,
                document.Status,
                document.CurrentStage);
            return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto> { Found = true, Conflict = true };
        }

        var extraction = await _extractionRepository.GetByDocumentIdAsync(document.Id, cancellationToken);
        if (extraction is null)
        {
            document.AddAudit("WorkspaceAccessDenied", request.ViewerId);
            await _documentRepository.UpsertAsync(document, cancellationToken);
            return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto> { Found = true, Conflict = true };
        }

        var accessContext = new ReviewWorkspaceAccessContext(
            request.ViewerId,
            request.TenantId,
            request.CanView,
            request.CanDownload,
            request.CanReview,
            request.CanApprove,
            request.CanReject,
            request.CanEditFields);

        document.AddAudit("ReviewWorkspaceOpened", request.ViewerId);
        document.AddAudit("ReviewWorkspaceViewed", request.ViewerId);
        document.AddAudit("WorkspaceLoaded", request.ViewerId);
        await _documentRepository.UpsertAsync(document, cancellationToken);
        _logger.LogInformation(
            "Review Workspace Accessed for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
            document.Id,
            document.Status,
            document.CurrentStage);

        return new DocumentViewerAccessResult<DocumentReviewWorkspaceDto>
        {
            Found = true,
            Data = DocumentMappingProfile.ToReviewWorkspaceDto(document, extraction, accessContext)
        };
    }
}

internal static class ReviewWorkspaceSecurity
{
    public static bool CanOpenWorkspace(GetDocumentReviewWorkspaceQuery request, DocumentContext document)
    {
        return request.CanView
            && document.Status == DocumentStatus.ReviewRequired
            && document.CurrentStage == ProcessingStage.ExtractionCompleted
            && (document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath));
    }
}

internal static class ReviewWorkspaceValidation
{
    public static bool IsCorrupted(DocumentContext document)
    {
        return document.ContentBytes.Length == 0
            && string.IsNullOrWhiteSpace(document.StoragePath)
            || document.ExtractionResult is null
            || document.Status != DocumentStatus.ReviewRequired
            || document.CurrentStage != ProcessingStage.ExtractionCompleted;
    }
}
