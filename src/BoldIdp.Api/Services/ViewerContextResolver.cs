using System.Security.Claims;
using BoldIdp.Application.Reviews.Authorization;

namespace BoldIdp.Api.Services;

/// <summary>
/// Resolves the viewer context from the authenticated principal.
/// </summary>
public interface IViewerContextResolver
{
    /// <summary>
    /// Resolves the viewer context for the specified user principal.
    /// </summary>
    /// <param name="user">The authenticated user principal.</param>
    /// <returns>The resolved viewer context.</returns>
    ViewerContext Resolve(ClaimsPrincipal user);
}

internal sealed class ViewerContextResolver : IViewerContextResolver
{
    private readonly BoldIdp.Application.ITenantProvider _tenantProvider;

    public ViewerContextResolver(BoldIdp.Application.ITenantProvider tenantProvider)
    {
        _tenantProvider = tenantProvider;
    }

    public ViewerContext Resolve(ClaimsPrincipal user)
    {
        var viewerId = user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue("sub")
            ?? user.Identity?.Name;

        // TEMPORARY: tenant claims are ignored. Remove when SDK-015 Multi-Tenant Framework is implemented.
        Guid? tenantId = _tenantProvider.GetTenantId();

        // Downloads: Tenant Administrators and everyone who can work reviews (Manual Review Operator, Processing Supervisor).
        var isTenantAdmin = user.IsInRole("TenantAdmin");
        var canDownload = isTenantAdmin || user.HasClaim(ReviewPermissions.ClaimType, ReviewPermissions.Work);

        // Only for the older /documents/{id}/review-workspace address. Reviewers use /reviews, which checks permissions and schema scope.
        var canReview = isTenantAdmin;

        return new ViewerContext(viewerId, tenantId, canDownload, canReview, canReview, canReview, canReview, canReview);
    }
}

/// <summary>
/// Captures the resolved viewer identity and permissions used by the API layer.
/// </summary>
public sealed class ViewerContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ViewerContext"/> class.
    /// </summary>
    /// <param name="viewerId">The viewer identifier.</param>
    /// <param name="tenantId">The resolved tenant identifier.</param>
    /// <param name="canDownload">A value indicating whether downloads are allowed.</param>
    /// <param name="canViewReviewWorkspace">A value indicating whether the review workspace is visible.</param>
    /// <param name="canReview">A value indicating whether review actions are allowed.</param>
    /// <param name="canApprove">A value indicating whether approvals are allowed.</param>
    /// <param name="canReject">A value indicating whether rejections are allowed.</param>
    /// <param name="canEditFields">A value indicating whether field edits are allowed.</param>
    public ViewerContext(
        string? viewerId,
        Guid? tenantId,
        bool canDownload,
        bool canViewReviewWorkspace,
        bool canReview,
        bool canApprove,
        bool canReject,
        bool canEditFields)
    {
        ViewerId = viewerId;
        TenantId = tenantId;
        CanDownload = canDownload;
        CanViewReviewWorkspace = canViewReviewWorkspace;
        CanReview = canReview;
        CanApprove = canApprove;
        CanReject = canReject;
        CanEditFields = canEditFields;
    }

    /// <summary>
    /// Gets the viewer identifier.
    /// </summary>
    public string? ViewerId { get; }

    /// <summary>
    /// Gets the resolved tenant identifier.
    /// </summary>
    public Guid? TenantId { get; }

    /// <summary>
    /// Gets a value indicating whether downloads are allowed.
    /// </summary>
    public bool CanDownload { get; }

    /// <summary>
    /// Gets a value indicating whether the review workspace is visible.
    /// </summary>
    public bool CanViewReviewWorkspace { get; }

    /// <summary>
    /// Gets a value indicating whether review actions are allowed.
    /// </summary>
    public bool CanReview { get; }

    /// <summary>
    /// Gets a value indicating whether approvals are allowed.
    /// </summary>
    public bool CanApprove { get; }

    /// <summary>
    /// Gets a value indicating whether rejections are allowed.
    /// </summary>
    public bool CanReject { get; }

    /// <summary>
    /// Gets a value indicating whether field edits are allowed.
    /// </summary>
    public bool CanEditFields { get; }
}
