using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application;

/// <summary>
/// The address people use to open Bold IDP (<c>App:PublicUrl</c>, in Docker <c>App__PublicUrl</c>), for example https://idp.company.com.
/// Used for invitation and reset links, for the return address after a mailbox sign-in, and as an allowed web app address.
/// Never taken from the request: a forged Host header could then send a password-reset link to another site.
/// </summary>
public static class PublicUrl
{
    public const string SettingName = "App:PublicUrl";

    /// <summary>The address without a trailing slash; null when it is missing or not a full http(s) address.</summary>
    public static string? Get(IConfiguration configuration)
    {
        var value = configuration[SettingName]?.Trim();
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
            ? value!.TrimEnd('/')
            : null;
    }

    /// <summary>Web app addresses that may call the API and start a mailbox sign-in: the public address and <c>Cors:AllowedOrigins</c>.</summary>
    public static string[] AllowedOrigins(IConfiguration configuration)
    {
        var origins = (configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []).Select(o => o.Trim().TrimEnd('/'));
        if (Get(configuration) is { } url)
        {
            origins = origins.Append(new Uri(url).GetLeftPart(UriPartial.Authority));
        }

        return origins.Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

/// <summary>Fills the settings that follow from <see cref="PublicUrl"/>.</summary>
public sealed class PublicUrlDefaults : IPostConfigureOptions<IdentitySettings>, IPostConfigureOptions<EmailIntakeOptions>
{
    private readonly IConfiguration _configuration;

    public PublicUrlDefaults(IConfiguration configuration) => _configuration = configuration;

    /// <summary>The public address is the only source: Identity:InvitationBaseUrl is no longer a setting.</summary>
    public void PostConfigure(string? name, IdentitySettings options) => options.InvitationBaseUrl = PublicUrl.Get(_configuration) ?? string.Empty;

    /// <summary>EmailIntake:OAuth:RedirectBaseUrl wins when set, for an API on another address than the web app.</summary>
    public void PostConfigure(string? name, EmailIntakeOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.OAuth.RedirectBaseUrl))
        {
            options.OAuth.RedirectBaseUrl = PublicUrl.Get(_configuration);
        }
    }
}
