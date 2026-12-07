using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>Document upload and classification override. Carried in the "document_permission" claim; policy name equals the permission.</summary>
public static class DocumentPermissions
{
    public const string ClaimType = "document_permission";

    public const string Upload = "Documents.Upload";

    public const string Classify = "Documents.Classify";

    public static IReadOnlyList<string> All { get; } = new[] { Upload, Classify };

    public static AuthorizationOptions AddDocumentPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
