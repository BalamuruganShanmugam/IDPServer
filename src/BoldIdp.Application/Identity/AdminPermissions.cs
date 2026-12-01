using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>Administration permissions. Carried in the "admin_permission" claim; policy name equals the permission.</summary>
public static class AdminPermissions
{
    public const string ClaimType = "admin_permission";

    public const string UsersManage = "Admin.Users.Manage";
    public const string AuditRead = "Admin.Audit.Read";

    public static IReadOnlyList<string> All { get; } = new[] { UsersManage, AuditRead };

    public static AuthorizationOptions AddAdminPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
