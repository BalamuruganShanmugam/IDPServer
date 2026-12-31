using System.Security.Claims;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>
/// The one place that turns a user and their roles into the principal that permission and schema checks read.
/// Used by the server for a session token and by BoldIdp.Hosting for both login ways, so both apply the same rights.
/// </summary>
public static class CallerPrincipal
{
    public const string SessionIdClaim = "session_id";

    /// <summary>A user signed in by Bold IDP.</summary>
    public static ClaimsPrincipal ForSession(TenantUser user, AuthSession session, string authenticationType) => Create(
        user.Id, user.Name, user.Roles, authenticationType,
        new Claim(ClaimTypes.Email, user.Email), new Claim(SessionIdClaim, session.Id.ToString()));

    /// <summary>A user signed in by the app that hosts Bold IDP.</summary>
    public static ClaimsPrincipal ForApp(Guid userId, string name, IReadOnlyList<RoleAssignment> roles, string authenticationType) =>
        Create(userId, name, roles, authenticationType);

    private static ClaimsPrincipal Create(Guid userId, string name, IReadOnlyList<RoleAssignment> roles, string authenticationType, params Claim[] more)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("sub", userId.ToString()),
            new(ClaimTypes.Name, name)
        };
        claims.AddRange(more);
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r.Role.ToString())));
        claims.AddRange(RolePermissionMap.ClaimsFor(roles.Select(r => r.Role)).Select(c => new Claim(c.ClaimType, c.Permission)));
        claims.AddRange(PermissionScopes.ToClaims(PermissionScopes.For(roles)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }
}
