using System.Security.Claims;

namespace BoldIdp.Application.Identity;

/// <summary>What a signed-in user may do with a document's file and its older review view. Used by the server and by BoldIdp.Hosting.</summary>
public static class ViewerRights
{
    /// <summary>The ID written to the document's history.</summary>
    public static string? ViewerId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? user.Identity?.Name;

    public static bool CanDownload(ClaimsPrincipal user) => user.IsInRole("TenantAdmin") || user.IsInRole("Reviewer");

    public static bool CanReview(ClaimsPrincipal user) => user.IsInRole("TenantAdmin") || user.IsInRole("Reviewer");
}
