using Asp.Versioning;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Application.Reviews.Workspace;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Review queue and statistics (S-004R §2.1, §2.9). Tenant comes from the token (§10.1).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reviews")]
[Produces("application/json", "application/problem+json")]
public sealed class ReviewsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IReviewPrincipalResolver _principal;

    public ReviewsController(IMediator mediator, IReviewPrincipalResolver principal)
    {
        _mediator = mediator;
        _principal = principal;
    }

    /// <summary>Lists reviews for the Needs Review, In Review, Approved and Rejected views.</summary>
    [HttpGet(Name = "GetReviewQueue")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ReviewQueueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ReviewQueueResponse>> GetQueue(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string[]? status = null,
        [FromQuery] string[]? reason = null,
        [FromQuery] string? assignedTo = null,
        [FromQuery] string? search = null,
        [FromQuery] string? updatedFrom = null,
        [FromQuery] string? updatedTo = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(
            new GetReviewQueueQuery(caller.TenantId, caller.UserId, page, pageSize, status, reason, assignedTo, search, updatedFrom, updatedTo, sortBy, sortDirection),
            cancellationToken);
        return Ok(result);
    }

    /// <summary>Queue statistics for tab badges and analytics.</summary>
    [HttpGet("stats", Name = "GetReviewStats")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ReviewStatsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ReviewStatsResponse>> GetStats(CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        return Ok(await _mediator.Send(new GetReviewStatsQuery(caller.TenantId), cancellationToken));
    }

    /// <summary>Paged audit trail of one review, ascending by occurredAt (S-004R §2.8).</summary>
    [HttpGet("{reviewId:guid}/audit", Name = "GetReviewAudit")]
    [Authorize(Policy = ReviewPermissions.AuditRead)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Audit.ReviewAuditResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BoldIdp.Application.Reviews.Audit.ReviewAuditResponse>> GetAudit(
        [FromRoute] Guid reviewId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? eventType = null,
        [FromQuery] string? fieldId = null,
        CancellationToken cancellationToken = default)
    {
        var caller = _principal.Resolve(User);
        _ = caller.RequireUserId(); // audit access is attributable (401 without a valid user id)
        return Ok(await _mediator.Send(
            new BoldIdp.Application.Reviews.Audit.GetReviewAuditQuery(caller.TenantId, reviewId, page, pageSize, eventType, fieldId),
            cancellationToken));
    }

    /// <summary>Canonical lifecycle history of the review's document: the same timeline as GET /documents/{id}/history.</summary>
    [HttpGet("{reviewId:guid}/history", Name = "GetReviewHistory")]
    [Authorize(Policy = ReviewPermissions.AuditRead)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Contracts.Documents.DocumentHistoryEventDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Contracts.Documents.DocumentHistoryEventDto>>> GetHistory(
        [FromRoute] Guid reviewId,
        [FromQuery] string? category = null,
        [FromQuery] string? performedBy = null,
        [FromQuery] string? eventType = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var caller = _principal.Resolve(User);
        _ = caller.RequireUserId();
        return Ok(await _mediator.Send(
            new BoldIdp.Application.Documents.GetReviewHistoryQuery(caller.TenantId, reviewId, category, performedBy, eventType, from, to),
            cancellationToken));
    }

    /// <summary>Export of the filtered audit trail as JSON or CSV, integrity-verified (S-004R §8.4).</summary>
    [HttpGet("{reviewId:guid}/audit/export", Name = "ExportReviewAudit")]
    [Authorize(Policy = ReviewPermissions.AuditRead)]
    [Produces("application/json", "text/csv", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportAudit(
        [FromRoute] Guid reviewId,
        [FromQuery] string? format = "json",
        [FromQuery] string? eventType = null,
        [FromQuery] string? fieldId = null,
        [FromQuery] string? from = null,
        [FromQuery] string? to = null,
        CancellationToken cancellationToken = default)
    {
        var caller = _principal.Resolve(User);
        _ = caller.RequireUserId(); // audit access is attributable (401 without a valid user id)
        var result = await _mediator.Send(
            new BoldIdp.Application.Reviews.Audit.ExportReviewAuditQuery(caller.TenantId, reviewId, format, eventType, fieldId, from, to),
            cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }

    /// <summary>Everything the Human Validation Center needs to render one review. Read-only (S-004R §2.2).</summary>
    [HttpGet("{reviewId:guid}/workspace", Name = "GetReviewWorkspace")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ReviewWorkspaceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReviewWorkspaceResponse>> GetWorkspace([FromRoute] Guid reviewId, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(new GetReviewWorkspaceQuery(caller.TenantId, caller.UserId, reviewId), cancellationToken);
        Response.Headers.ETag = $"\"{result.Review.RowVersion}\"";
        return Ok(result);
    }

    /// <summary>Runs the schema's validation rules on the review with unsaved edits applied. Saves nothing.</summary>
    [HttpPost("{reviewId:guid}/validate", Name = "ValidateReview")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(ReviewWorkspaceValidationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReviewWorkspaceValidationDto?>> Validate([FromRoute] Guid reviewId, [FromBody] ValidateReviewRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        return Ok(await _mediator.Send(new ValidateReviewQuery(caller.TenantId, reviewId, body.ModifiedFields), cancellationToken));
    }

    /// <summary>Acquires or renews the edit lock; starts a NeedsReview review (S-004R §2.4).</summary>
    [HttpPost("{reviewId:guid}/lock", Name = "AcquireReviewLock")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(ReviewLockResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<ReviewLockResponse>> AcquireLock([FromRoute] Guid reviewId, [FromBody] AcquireReviewLockRequest? body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(
            new AcquireReviewLockCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body?.CorrelationId, body?.SessionId, body?.LockGeneration, body?.NewSession ?? false),
            cancellationToken);
        Response.Headers.ETag = $"\"{result.RowVersion}\"";
        return Ok(result);
    }

    /// <summary>Releases the lock. Idempotent. Owner or Review.ForceUnlock (S-004R §2.4).</summary>
    [HttpPost("{reviewId:guid}/unlock", Name = "ReleaseReviewLock")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReleaseLock([FromRoute] Guid reviewId, [FromBody] ReleaseReviewLockRequest? body, CancellationToken cancellationToken)
    {
        if (body?.Reason is { } reason && !ReviewUnlockReasons.Allowed.Contains(reason))
        {
            throw new BoldIdp.Application.Reviews.Errors.ReviewRequestValidationException(
                new[] { new BoldIdp.Application.Reviews.Contracts.ValidationErrorDto("reason", "Reason must be one of exit, logout, pageClose, admin.", "InvalidValue") },
                "The unlock reason is invalid.");
        }

        var caller = _principal.Resolve(User);
        await _mediator.Send(
            new ReleaseReviewLockCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.ForceUnlock), body?.SessionId, body?.Reason),
            cancellationToken);
        return NoContent();
    }

    /// <summary>Keeps the lease of the caller's lock session alive; reports user activity (Phase 1 heartbeat).</summary>
    [HttpPost("{reviewId:guid}/lock/heartbeat", Name = "HeartbeatReviewLock")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(HeartbeatReviewLockResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<HeartbeatReviewLockResponse>> HeartbeatLock([FromRoute] Guid reviewId, [FromBody] HeartbeatReviewLockRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        return Ok(await _mediator.Send(new HeartbeatReviewLockCommand(caller.TenantId, caller.RequireUserId(), reviewId, body.SessionId, body.LockGeneration, body.UserActive), cancellationToken));
    }

    /// <summary>Saves partial progress without completing the review (S-004R §2.3).</summary>
    [HttpPost("{reviewId:guid}/draft", Name = "SaveReviewDraft")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(SaveReviewDraftResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<SaveReviewDraftResponse>> SaveDraft([FromRoute] Guid reviewId, [FromBody] SaveReviewDraftRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(
            new SaveReviewDraftCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body.ModifiedFields, body.Notes, body.RowVersion, body.CorrelationId, body.RowOperations, body.SessionId, body.LockGeneration),
            cancellationToken);
        Response.Headers.ETag = $"\"{result.RowVersion}\"";
        return Ok(result);
    }

    /// <summary>Approves the review and finalizes the data (S-004R §2.5).</summary>
    [HttpPost("{reviewId:guid}/approve", Name = "ApproveReview")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(ApproveReviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<ApproveReviewResponse>> Approve([FromRoute] Guid reviewId, [FromBody] ApproveReviewRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(
            new ApproveReviewCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body.ModifiedFields, body.Notes, body.RowVersion, body.CorrelationId, body.OverrideReason, caller.Permissions.Contains(ReviewPermissions.Override), body.SessionId, body.LockGeneration),
            cancellationToken);
        return Ok(result);
    }

    /// <summary>Picks the schema of the reviewed document (ST-SCHSEL 9). Another schema than the current one replaces this review with a fresh one.</summary>
    [HttpPost("{reviewId:guid}/schema", Name = "ChooseReviewSchema")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(ChooseReviewSchemaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<ChooseReviewSchemaResponse>> ChooseSchema([FromRoute] Guid reviewId, [FromBody] ChooseReviewSchemaRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        return Ok(await _mediator.Send(
            new ChooseReviewSchemaCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body.SchemaName, body.RowVersion, body.CorrelationId, body.SessionId, body.LockGeneration),
            cancellationToken));
    }

    /// <summary>Rejects the review; terminal (S-004R §2.6).</summary>
    [HttpPost("{reviewId:guid}/reject", Name = "RejectReview")]
    [Authorize(Policy = ReviewPermissions.Work)]
    [ProducesResponseType(typeof(RejectReviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status423Locked)]
    public async Task<ActionResult<RejectReviewResponse>> Reject([FromRoute] Guid reviewId, [FromBody] RejectReviewRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(
            new RejectReviewCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body.Reason, body.Notes, body.RowVersion, body.CorrelationId, body.SessionId, body.LockGeneration),
            cancellationToken);
        return Ok(result);
    }

    /// <summary>People a review can be assigned to: active users with a review role, with the number of open reviews each holds.</summary>
    [HttpGet("reviewers", Name = "GetAssignableReviewers")]
    [Authorize(Policy = ReviewPermissions.Assign)]
    [ProducesResponseType(typeof(IReadOnlyList<BoldIdp.Application.Reviews.Assignment.AssignableReviewerDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<BoldIdp.Application.Reviews.Assignment.AssignableReviewerDto>>> GetReviewers(CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        return Ok(await _mediator.Send(new BoldIdp.Application.Reviews.Assignment.GetAssignableReviewersQuery(caller.TenantId), cancellationToken));
    }

    /// <summary>Assign a review (S-004R §2.7).</summary>
    [HttpPost("{reviewId:guid}/assign", Name = "AssignReview")]
    [Authorize(Policy = ReviewPermissions.Assign)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Assignment.AssignReviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<BoldIdp.Application.Reviews.Assignment.AssignReviewResponse>> Assign([FromRoute] Guid reviewId, [FromBody] AssignReviewRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(new BoldIdp.Application.Reviews.Assignment.AssignReviewCommand(caller.TenantId, caller.RequireUserId(), reviewId, body.ReviewerId, body.Notes, body.RowVersion, body.CorrelationId), cancellationToken);
        return Ok(result);
    }

    /// <summary>Reassign a review (S-004R §2.7).</summary>
    [HttpPost("{reviewId:guid}/reassign", Name = "ReassignReview")]
    [Authorize(Policy = ReviewPermissions.Assign)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Assignment.ReassignReviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(BoldIdp.Application.Reviews.Errors.ReviewProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<BoldIdp.Application.Reviews.Assignment.ReassignReviewResponse>> Reassign([FromRoute] Guid reviewId, [FromBody] ReassignReviewRequest body, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        var result = await _mediator.Send(new BoldIdp.Application.Reviews.Assignment.ReassignReviewCommand(caller.TenantId, caller.RequireUserId(), reviewId, caller.Permissions.Contains(ReviewPermissions.Manage), body.ToReviewerId, body.Reason, body.Notes, body.RowVersion, body.CorrelationId), cancellationToken);
        return Ok(result);
    }
}
