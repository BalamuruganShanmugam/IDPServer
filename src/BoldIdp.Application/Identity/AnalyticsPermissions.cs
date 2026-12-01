using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>Monitor and Analytics read access (ST-011). Carried in the "analytics_permission" claim; policy name equals the permission.</summary>
public static class AnalyticsPermissions
{
    public const string ClaimType = "analytics_permission";

    public const string Read = "Analytics.Read";

    public static IReadOnlyList<string> All { get; } = new[] { Read };

    public static AuthorizationOptions AddAnalyticsPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
