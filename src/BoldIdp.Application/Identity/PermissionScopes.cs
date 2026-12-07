using System.Security.Claims;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>The schemas (package ids) one permission covers. <see cref="AllSchemas"/> includes schemas created later.</summary>
public sealed record PermissionScope(bool AllSchemas, IReadOnlyList<string> SchemaIds)
{
    public static PermissionScope All { get; } = new(true, Array.Empty<string>());

    public bool Covers(string? schemaId) =>
        AllSchemas || (schemaId is not null && SchemaIds.Contains(schemaId, StringComparer.Ordinal));
}

/// <summary>
/// FR-006: for each permission, the union of the schemas of the roles that grant it. A global role or "Allow All" covers all schemas.
/// Carried on the principal as "schema_scope" claims ("{permission}|*" or "{permission}|{schemaId}"; "{permission}|" when none).
/// </summary>
public static class PermissionScopes
{
    public const string ClaimType = "schema_scope";

    /// <summary>Pseudo-permission: the union of the scopes of all the caller's permissions (used where reading needs only sign-in, R-4.3).</summary>
    public const string Any = "*";

    public static IReadOnlyDictionary<string, PermissionScope> For(IEnumerable<RoleAssignment> assignments)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        var ids = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var assignment in assignments)
        {
            foreach (var permission in RolePermissionMap.PermissionsFor(new[] { assignment.Role }))
            {
                if (!ids.TryGetValue(permission, out var set))
                {
                    ids[permission] = set = new SortedSet<string>(StringComparer.Ordinal);
                }

                if (assignment.AllSchemas || !UserRoles.IsSchemaScoped(assignment.Role))
                {
                    all.Add(permission);
                }
                else
                {
                    set.UnionWith(assignment.SchemaIds);
                }
            }
        }

        return ids
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(
                p => p.Key,
                p => all.Contains(p.Key) ? PermissionScope.All : new PermissionScope(false, p.Value.ToArray()),
                StringComparer.Ordinal);
    }

    public static IEnumerable<Claim> ToClaims(IReadOnlyDictionary<string, PermissionScope> scopes)
    {
        foreach (var (permission, scope) in scopes)
        {
            if (scope.AllSchemas)
            {
                yield return new Claim(ClaimType, permission + "|*");
            }
            else if (scope.SchemaIds.Count == 0)
            {
                yield return new Claim(ClaimType, permission + "|");
            }
            else
            {
                foreach (var id in scope.SchemaIds)
                {
                    yield return new Claim(ClaimType, permission + "|" + id);
                }
            }
        }
    }

    /// <summary>
    /// The caller's scope for one permission. A principal without any scope claims (development placeholder sign-in) is not
    /// schema-limited; a principal with scope claims but none for this permission covers nothing.
    /// </summary>
    public static PermissionScope FromPrincipal(ClaimsPrincipal principal, string permission)
    {
        var claims = principal.FindAll(ClaimType).Select(c => c.Value).ToArray();
        if (claims.Length == 0)
        {
            return PermissionScope.All;
        }

        var prefix = permission + "|";
        var values = permission == Any
            ? claims.Select(v => v[(v.IndexOf('|') + 1)..]).ToArray()
            : claims.Where(v => v.StartsWith(prefix, StringComparison.Ordinal)).Select(v => v[prefix.Length..]).ToArray();
        if (values.Contains("*", StringComparer.Ordinal))
        {
            return PermissionScope.All;
        }

        return new PermissionScope(false, values.Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToArray());
    }
}
