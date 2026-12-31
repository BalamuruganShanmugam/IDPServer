using Asp.Versioning;
using BoldIdp.Api.Services;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Contracts.Documents;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Exposes document review workflow endpoints.
/// </summary>
[ApiController]
[Authorize(Policy = ReviewPermissions.Read)]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/documents/{documentId:guid}/review")]
public sealed class ReviewWorkflowController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IViewerContextResolver _viewerContextResolver;
    private readonly IReviewPrincipalResolver _principal;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewWorkflowController"/> class.
    /// </summary>
    /// <param name="mediator">The mediator used to dispatch review commands and queries.</param>
    /// <param name="viewerContextResolver">The viewer context resolver.</param>
    /// <param name="principal">The caller as the review API sees them, for the approval.</param>
    public ReviewWorkflowController(IMediator mediator, IViewerContextResolver viewerContextResolver, IReviewPrincipalResolver principal)
    {
        _principal = principal;
        _mediator = mediator;
        _viewerContextResolver = viewerContextResolver;
    }

    /// <summary>
    /// Gets the review view for a document.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(DocumentReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentReviewDto>> GetReview([FromRoute] Guid documentId, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentReviewQuery(documentId, viewerContext.ViewerId, viewerContext.TenantId, viewerContext.CanDownload), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Updates the editable review fields for a document.
    /// </summary>
    [HttpPost("fields")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(DocumentReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentReviewDto>> UpdateFields(
        [FromRoute] Guid documentId,
        [FromBody] ReviewFieldsRequest request,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new UpdateDocumentReviewFieldsCommand(documentId, request.Fields, viewerContext.ViewerId, viewerContext.TenantId), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Saves a review draft.
    /// </summary>
    [HttpPost("save")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(DocumentReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentReviewDto>> SaveDraft(
        [FromRoute] Guid documentId,
        [FromBody] ReviewSaveRequest request,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new SaveDocumentReviewDraftCommand(documentId, request.Comments, viewerContext.ViewerId, viewerContext.TenantId), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Approves the document's open review, with every check of POST /reviews/{reviewId}/approve. Prefer that address.
    /// </summary>
    [HttpPost("approve")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(DocumentReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status423Locked)]
    public async Task<ActionResult<DocumentReviewDto>> Approve(
        [FromRoute] Guid documentId,
        [FromBody] ReviewApproveRequest request,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var caller = _principal.Resolve(User);
        var approval = new BoldIdp.Application.Reviews.Decisions.ApproveReviewCommand(caller.TenantId, caller.RequireUserId(), Guid.Empty, caller.Permissions.Contains(ReviewPermissions.Manage), null,
            request.Comments, request.RowVersion, request.CorrelationId, request.OverrideReason, caller.Permissions.Contains(ReviewPermissions.Override), request.SessionId, request.LockGeneration);
        var response = await _mediator.Send(new ApproveDocumentReviewCommand(documentId, request.Comments, viewerContext.ViewerId, viewerContext.TenantId, approval), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Rejects a document review.
    /// </summary>
    [HttpPost("reject")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(DocumentReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentReviewDto>> Reject(
        [FromRoute] Guid documentId,
        [FromBody] ReviewRejectRequest request,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new RejectDocumentReviewCommand(documentId, request.Reason, request.Comments, viewerContext.ViewerId, viewerContext.TenantId), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }
}
