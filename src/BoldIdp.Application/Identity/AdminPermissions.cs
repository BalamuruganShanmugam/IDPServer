using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>Administration permissions. Carried in the "admin_permission" claim; policy name equals the permission.</summary>
public static class AdminPermissions
{
    public const string ClaimType = "admin_permission";

    public const string UsersManage = "Admin.Users.Manage";
    public const string AuditRead = "Admin.Audit.Read";

    /// <summary>Admin &gt; AI: read, save and test the tenant's AI connection, and read AI usage.</summary>
    public const string AiManage = "Admin.Ai.Manage";

    public static IReadOnlyList<string> All { get; } = new[] { UsersManage, AuditRead, AiManage };

    public static AuthorizationOptions AddAdminPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
