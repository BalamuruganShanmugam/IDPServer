using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Reviews.Authorization;

public static class ReviewAuthorizationPolicies
{
    /// <summary>Registers one policy per review permission; the policy name equals the permission (S-004R §10).</summary>
    public static AuthorizationOptions AddReviewPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in ReviewPermissions.All)
        {
            options.AddPolicy(permission, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(ReviewPermissions.ClaimType, permission));
        }

        return options;
    }
}
