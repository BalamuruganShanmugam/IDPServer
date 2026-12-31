using System.Security.Claims;
using BoldIdp.Application.Reviews.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>What a signed-in user may do with a document's file and its older review view. Used by the server and by BoldIdp.Hosting.</summary>
public static class ViewerRights
{
    /// <summary>The ID written to the document's history.</summary>
    public static string? ViewerId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? user.Identity?.Name;

    /// <summary>Tenant Administrators and everyone who can work reviews (Manual Review Operator, Processing Supervisor).</summary>
    public static bool CanDownload(ClaimsPrincipal user) => user.IsInRole("TenantAdmin") || user.HasClaim(ReviewPermissions.ClaimType, ReviewPermissions.Work);

    /// <summary>Only for the older review view of a document. Reviewers use the reviews, which check permissions and schema scope.</summary>
    public static bool CanReview(ClaimsPrincipal user) => user.IsInRole("TenantAdmin");
}
