namespace BoldIdp.Domain.Identity;

/// <summary>One role given to one user, with its schema scope (master spec §6.1).</summary>
public sealed record RoleAssignment(UserRole Role, bool AllSchemas, IReadOnlyList<string> SchemaIds)
{
    /// <summary>
    /// Non-scoped roles always become AllSchemas = true with no ids.
    /// Scoped roles with AllSchemas = true keep no ids.
    /// Scoped roles with AllSchemas = false keep distinct, trimmed, non-empty ids in the given order.
    /// </summary>
    public RoleAssignment Normalize()
    {
        if (!UserRoles.IsSchemaScoped(Role) || AllSchemas)
        {
            return new RoleAssignment(Role, true, Array.Empty<string>());
        }

        var ids = (SchemaIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new RoleAssignment(Role, false, ids);
    }

    /// <summary>Keeps the first assignment per role, normalizes each, and sorts by display order.</summary>
    public static IReadOnlyList<RoleAssignment> NormalizeAll(IEnumerable<RoleAssignment> roles) =>
        (roles ?? Array.Empty<RoleAssignment>())
            .GroupBy(r => r.Role)
            .Select(g => g.First().Normalize())
            .OrderBy(r => (int)r.Role)
            .ToArray();

    /// <summary>True when both have the same flag and the same ids in the same order.</summary>
    public bool SameScopeAs(RoleAssignment other) =>
        AllSchemas == other.AllSchemas && SchemaIds.SequenceEqual(other.SchemaIds, StringComparer.Ordinal);
}
