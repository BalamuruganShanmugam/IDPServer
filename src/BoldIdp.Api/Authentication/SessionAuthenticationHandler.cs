using System.Security.Claims;
using System.Text.Encodings.Web;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BoldIdp.Api.Authentication;

public static class SessionAuthenticationDefaults
{
    /// <summary>The default scheme. It forwards to Session or Placeholder per request.</summary>
    public const string PolicyScheme = "BoldIdp";
    public const string Scheme = "Session";
    public const string PlaceholderScheme = "Placeholder";
    public const string SessionIdClaim = "session_id";
}

/// <summary>Bearer session tokens (R19). Re-reads the user on every request, so disable and role changes apply at once.</summary>
internal sealed class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly AuthService _auth;

    public SessionAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthService auth)
        : base(options, logger, encoder)
    {
        _auth = auth;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header["Bearer ".Length..].Trim();
        var result = await _auth.AuthenticateAsync(token, Context.RequestAborted);
        if (result is null)
        {
            return AuthenticateResult.Fail("The session is invalid or has expired.");
        }

        var (user, session) = result.Value;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new("sub", user.Id.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email),
            new(SessionAuthenticationDefaults.SessionIdClaim, session.Id.ToString())
        };
        claims.AddRange(user.Roles.Select(r => new Claim(ClaimTypes.Role, r.Role.ToString())));
        claims.AddRange(RolePermissionMap.ClaimsFor(user.Roles.Select(r => r.Role)).Select(c => new Claim(c.ClaimType, c.Permission)));
        claims.AddRange(PermissionScopes.ToClaims(PermissionScopes.For(user.Roles)));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
