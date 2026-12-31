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
    public const string SessionIdClaim = CallerPrincipal.SessionIdClaim;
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
        var principal = CallerPrincipal.ForSession(user, session, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
