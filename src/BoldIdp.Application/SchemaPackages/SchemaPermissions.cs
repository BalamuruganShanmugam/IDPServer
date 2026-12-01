using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>Schema administration permissions (S-005R). Carried in the "permission" claim; policy name equals the permission.</summary>
public static class SchemaPermissions
{
    public const string ClaimType = "schema_permission";

    public const string Read = "Schema.Read";
    public const string Manage = "Schema.Manage";

    public static IReadOnlyList<string> All { get; } = new[] { Read, Manage };

    public static AuthorizationOptions AddSchemaPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
