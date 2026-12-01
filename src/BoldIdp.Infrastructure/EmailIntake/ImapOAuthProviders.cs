using System.Text;
using System.Text.Json;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// Microsoft sign-in for IMAP sources. Uses the same app registration as Microsoft 365 (EmailIntake:OAuth:Microsoft) but asks for
/// the Exchange Online IMAP permission instead of Microsoft Graph mail permissions. The access token is for outlook.office.com,
/// so it cannot call Graph: the signed-in address is read from the id token.
/// </summary>
public sealed class ImapMicrosoftOAuthProvider : OAuthProviderBase
{
    public const string ImapScope = "https://outlook.office.com/IMAP.AccessAsUser.All";
    public const string Scopes = "offline_access openid email profile " + ImapScope;

    private readonly OAuthClientOptions _client;

    public ImapMicrosoftOAuthProvider(IHttpClientFactory http, IOptions<EmailIntakeOptions> options) : base(http) => _client = options.Value.OAuth.Microsoft;

    public override EmailSourceType Type => EmailSourceType.ImapOutlook;

    public override string RouteName => "imap-microsoft";

    public override bool IsConfigured => _client.IsConfigured;

    protected override OAuthClientOptions Client => _client;

    protected override string RequiredScope => "IMAP.AccessAsUser.All";

    private string Authority => $"https://login.microsoftonline.com/{Uri.EscapeDataString(string.IsNullOrWhiteSpace(_client.Tenant) ? "organizations" : _client.Tenant!)}/oauth2/v2.0";

    protected override string TokenEndpoint => Authority + "/token";

    protected override IEnumerable<KeyValuePair<string, string>> RefreshExtras() => new[] { new KeyValuePair<string, string>("scope", Scopes) };

    public override string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri) =>
        Authority + "/authorize?" + Query(new Dictionary<string, string>
        {
            ["client_id"] = _client.ClientId ?? string.Empty,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = Scopes,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account"
        });

    public override Task<string> GetAccountAsync(OAuthTokenResult tokens, CancellationToken cancellationToken = default) =>
        Task.FromResult(TokenClaims.Account(tokens.IdToken, "preferred_username", "email", "upn")
            ?? TokenClaims.Account(tokens.AccessToken, "upn", "unique_name", "preferred_username", "email")
            ?? throw new OAuthSignInException("The Microsoft account has no email address."));

    public override Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default) =>
        Task.FromResult(TokenClaims.Account(accessToken, "upn", "unique_name", "preferred_username", "email")
            ?? throw new OAuthSignInException("The Microsoft account has no email address."));
}

/// <summary>
/// Google sign-in for IMAP sources. Uses the same OAuth client as Gmail (EmailIntake:OAuth:Google) with the full mail scope that
/// Gmail IMAP requires (https://mail.google.com/, a restricted scope). The address is read from the id token or the userinfo endpoint.
/// </summary>
public sealed class ImapGoogleOAuthProvider : OAuthProviderBase
{
    public const string ImapScope = "https://mail.google.com/";
    public const string Scopes = "openid email " + ImapScope;

    private readonly OAuthClientOptions _client;

    public ImapGoogleOAuthProvider(IHttpClientFactory http, IOptions<EmailIntakeOptions> options) : base(http) => _client = options.Value.OAuth.Google;

    public override EmailSourceType Type => EmailSourceType.ImapGmail;

    public override string RouteName => "imap-google";

    public override bool IsConfigured => _client.IsConfigured;

    protected override OAuthClientOptions Client => _client;

    protected override string RequiredScope => "mail.google.com/";

    protected override string TokenEndpoint => "https://oauth2.googleapis.com/token";

    public override string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri) =>
        "https://accounts.google.com/o/oauth2/v2/auth?" + Query(new Dictionary<string, string>
        {
            ["client_id"] = _client.ClientId ?? string.Empty,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = Scopes,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            // offline + consent: Google returns a refresh token only on a consented offline sign-in.
            ["access_type"] = "offline",
            ["prompt"] = "consent select_account",
            ["include_granted_scopes"] = "true"
        });

    public override async Task<string> GetAccountAsync(OAuthTokenResult tokens, CancellationToken cancellationToken = default) =>
        TokenClaims.Account(tokens.IdToken, "email") ?? await GetAccountAsync(tokens.AccessToken, cancellationToken);

    public override async Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var profile = await GetJsonAsync("https://openidconnect.googleapis.com/v1/userinfo", accessToken, cancellationToken);
        return profile.TryGetProperty("email", out var e) && !string.IsNullOrWhiteSpace(e.GetString())
            ? e.GetString()!
            : throw new OAuthSignInException("The Google account has no email address.");
    }

    public override async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        using var response = await CreateClient().PostAsync("https://oauth2.googleapis.com/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }), cancellationToken);
    }
}

/// <summary>
/// Reads an email-like claim from a JWT payload. The tokens come straight from the provider's token endpoint over TLS
/// (confidential client), so the signature is not checked here (OpenID Connect Core 3.1.3.7). Never used for authorization.
/// </summary>
public static class TokenClaims
{
    public static string? Account(string? jwt, params string[] claims)
    {
        var parts = (jwt ?? string.Empty).Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - payload.Length % 4) % 4), '=');
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            foreach (var claim in claims)
            {
                if (json.RootElement.TryGetProperty(claim, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    var text = value.GetString();
                    if (!string.IsNullOrWhiteSpace(text) && text.Contains('@'))
                    {
                        return text.Trim();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            // Opaque token (for example a Google access token): the caller falls back to another source.
        }

        return null;
    }
}
