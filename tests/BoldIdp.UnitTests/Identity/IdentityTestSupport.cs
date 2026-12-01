using BoldIdp.Domain.Identity;

namespace BoldIdp.UnitTests.Identity;

internal sealed class FixedClock : TimeProvider
{
    public FixedClock(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class IdentityTestSupport
{
    public static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly DateTimeOffset Now = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    public static RoleAssignment Role(UserRole role, bool allSchemas = true, params string[] schemaIds) => new(role, allSchemas, schemaIds);

    /// <summary>An Invited user whose invitation was issued at <see cref="Now"/>.</summary>
    public static TenantUser Invited(string name = "Marco Ortiz", string email = "marco@contoso.example", params RoleAssignment[] roles)
    {
        var user = TenantUser.CreateInvited(Tenant, name, email, roles.Length == 0 ? new[] { Role(UserRole.DocumentProcessor) } : roles, Now);
        user.IssueInvitation("hash-1", Now);
        return user;
    }

    /// <summary>An Active user (bootstrap path).</summary>
    public static TenantUser Active(string name = "Asha Verma", string email = "asha@contoso.example", params RoleAssignment[] roles) =>
        TenantUser.CreateActive(Tenant, name, email, roles.Length == 0 ? new[] { Role(UserRole.TenantAdmin) } : roles, "pw-hash", Now);
}
