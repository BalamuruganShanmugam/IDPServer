using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.SchemaPackages;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace BoldIdp.Api.Authentication;

internal sealed class PlaceholderAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private const string DefaultUserId = "22222222-2222-2222-2222-222222222222";

    public PlaceholderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var userId = ResolveHeaderValue("X-User-Id", DefaultUserId);
        var userName = ResolveHeaderValue("X-User-Name", "Demo User");
        var role = ResolveHeaderValue("X-User-Role", "TenantAdmin");

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim("sub", userId),
            new Claim(ClaimTypes.Name, userName),
            new Claim(ClaimTypes.Role, role)
        };

        foreach (var permission in ResolvePermissions())
        {
            claims.Add(new Claim(ReviewPermissions.ClaimType, permission));
        }

        var requestedPermissions = ResolveHeaderValue("X-User-Permissions", string.Empty);
        foreach (var permission in SchemaPermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(SchemaPermissions.ClaimType, permission));
            }
        }

        // S-009C: integrations permissions follow the same narrowing rule as schema permissions.
        foreach (var permission in BoldIdp.Application.EmailIntake.EmailIntakePermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(BoldIdp.Application.EmailIntake.EmailIntakePermissions.ClaimType, permission));
            }
        }

        // Admin permissions follow the same narrowing rule as schema permissions.
        foreach (var permission in BoldIdp.Application.Identity.AdminPermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(BoldIdp.Application.Identity.AdminPermissions.ClaimType, permission));
            }
        }

        foreach (var permission in BoldIdp.Application.Identity.DocumentPermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(BoldIdp.Application.Identity.DocumentPermissions.ClaimType, permission));
            }
        }

        foreach (var permission in BoldIdp.Application.Identity.AnalyticsPermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(BoldIdp.Application.Identity.AnalyticsPermissions.ClaimType, permission));
            }
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    /// <summary>Placeholder identity holds every review permission; X-User-Permissions (comma separated) narrows it for testing.</summary>
    private IEnumerable<string> ResolvePermissions()
    {
        var requested = ResolveHeaderValue("X-User-Permissions", string.Empty);
        if (string.IsNullOrWhiteSpace(requested))
        {
            return ReviewPermissions.All;
        }

        return requested.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => ReviewPermissions.All.Contains(p));
    }

    private string ResolveHeaderValue(string headerName, string fallback)
    {
        if (Request.Headers.TryGetValue(headerName, out var values))
        {
            var value = values.ToString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return fallback;
    }
}