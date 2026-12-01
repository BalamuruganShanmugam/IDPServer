using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>Token endpoint calls shared by the Microsoft and Google providers. Tokens are never logged.</summary>
public abstract class OAuthProviderBase : IMailboxOAuthProvider
{
    public const string HttpClientName = "BoldIdp.EmailIntake.OAuth";

    private readonly IHttpClientFactory _http;

    protected OAuthProviderBase(IHttpClientFactory http) => _http = http;

    public abstract EmailSourceType Type { get; }

    public abstract string RouteName { get; }

    public abstract bool IsConfigured { get; }

    protected abstract string TokenEndpoint { get; }

    protected abstract OAuthClientOptions Client { get; }

    public abstract string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri);

    public abstract Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default);

    public virtual Task<string> GetAccountAsync(OAuthTokenResult tokens, CancellationToken cancellationToken = default) => GetAccountAsync(tokens.AccessToken, cancellationToken);

    public virtual Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Scope the user must have granted; checked after the code exchange because consent screens let users untick scopes.</summary>
    protected abstract string RequiredScope { get; }

    protected virtual IEnumerable<KeyValuePair<string, string>> RefreshExtras() => Array.Empty<KeyValuePair<string, string>>();

    public async Task<OAuthTokenResult> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken = default)
    {
        var result = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = Client.ClientId ?? string.Empty,
            ["client_secret"] = Client.ClientSecret ?? string.Empty,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier
        }, cancellationToken);

        if (!result.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(s => s.EndsWith(RequiredScope, StringComparison.OrdinalIgnoreCase)))
        {
            throw new OAuthSignInException($"Bold IDP needs mail permission ({RequiredScope}). Sign in again and allow all requested permissions.");
        }

        return result;
    }

    public Task<OAuthTokenResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new MailboxAuthenticationException("The saved sign-in can no longer be read. Sign in again.");
        }

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = Client.ClientId ?? string.Empty,
            ["client_secret"] = Client.ClientSecret ?? string.Empty,
            ["refresh_token"] = refreshToken
        };
        foreach (var extra in RefreshExtras()) form[extra.Key] = extra.Value;
        return PostTokenAsync(form, cancellationToken);
    }

    protected HttpClient CreateClient() => _http.CreateClient(HttpClientName);

    protected async Task<JsonElement> GetJsonAsync(string url, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await CreateClient().SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Include the provider's own explanation (for example "Gmail API has not been used in project ... or it is disabled").
            string? reason = null;
            try
            {
                var error = JsonDocument.Parse(body).RootElement.GetProperty("error");
                reason = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) ? m.GetString() : error.ToString();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
            }

            throw response.StatusCode == HttpStatusCode.Unauthorized
                ? (Exception)new MailboxAuthenticationException("The sign-in was rejected.")
                : new OAuthSignInException($"Reading the signed-in account failed ({(int)response.StatusCode})" + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason}"));
        }

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<OAuthTokenResult> PostTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await CreateClient().PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new MailboxTransientException($"{Type} sign-in service could not be reached.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonElement json;
            try
            {
                json = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body).RootElement.Clone();
            }
            catch (JsonException)
            {
                json = JsonDocument.Parse("{}").RootElement.Clone();
            }

            if (!response.IsSuccessStatusCode)
            {
                var error = json.TryGetProperty("error", out var e) ? e.GetString() : null;
                if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new MailboxTransientException($"{Type} sign-in service is busy ({(int)response.StatusCode}).");
                }

                // invalid_grant: expired, revoked or password changed. interaction_required: MFA/conditional access needs the user.
                throw new MailboxAuthenticationException(error is "invalid_grant" or "interaction_required" or "consent_required"
                    ? "Sign-in expired. The account's password changed or access was revoked. Sign in again."
                    : $"Sign-in failed ({error ?? ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)}).");
            }

            var accessToken = json.TryGetProperty("access_token", out var at) ? at.GetString() : null;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                throw new MailboxAuthenticationException("The sign-in service returned no access token.");
            }

            return new OAuthTokenResult(
                accessToken,
                json.TryGetProperty("expires_in", out var exp) && exp.TryGetInt32(out var seconds) ? seconds : 3600,
                json.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
                json.TryGetProperty("scope", out var sc) ? sc.GetString() ?? string.Empty : string.Empty,
                json.TryGetProperty("id_token", out var it) && it.ValueKind == JsonValueKind.String ? it.GetString() : null);
        }
    }

    protected static string Query(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("&", values.Select(v => Uri.EscapeDataString(v.Key) + "=" + Uri.EscapeDataString(v.Value)));
}

/// <summary>Microsoft identity platform v2.0 with delegated Microsoft Graph mail permissions.</summary>
public sealed class MicrosoftOAuthProvider : OAuthProviderBase
{
    public const string Scopes = "offline_access openid email profile User.Read Mail.ReadWrite Mail.ReadWrite.Shared";

    /// <summary>Read-only testing mode: only what an organisation that grants Mail.Read allows.</summary>
    public const string ReadOnlyScopes = "offline_access openid email profile User.Read Mail.Read";

    private readonly OAuthClientOptions _client;

    public MicrosoftOAuthProvider(IHttpClientFactory http, IOptions<EmailIntakeOptions> options) : base(http) => _client = options.Value.OAuth.Microsoft;

    public override EmailSourceType Type => EmailSourceType.Microsoft365;

    public override string RouteName => "microsoft";

    public override bool IsConfigured => _client.IsConfigured;

    protected override OAuthClientOptions Client => _client;

    protected override string RequiredScope => _client.ReadOnly ? "Mail.Read" : "Mail.ReadWrite";

    private string RequestedScopes => _client.ReadOnly ? ReadOnlyScopes : Scopes;

    private string Authority => $"https://login.microsoftonline.com/{Uri.EscapeDataString(string.IsNullOrWhiteSpace(_client.Tenant) ? "organizations" : _client.Tenant!)}/oauth2/v2.0";

    protected override string TokenEndpoint => Authority + "/token";

    protected override IEnumerable<KeyValuePair<string, string>> RefreshExtras() => new[] { new KeyValuePair<string, string>("scope", RequestedScopes) };

    public override string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri) =>
        Authority + "/authorize?" + Query(new Dictionary<string, string>
        {
            ["client_id"] = _client.ClientId ?? string.Empty,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = RequestedScopes,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account"
        });

    public override async Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var me = await GetJsonAsync("https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName", accessToken, cancellationToken);
        var mail = me.TryGetProperty("mail", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        var upn = me.TryGetProperty("userPrincipalName", out var u) ? u.GetString() : null;
        return (string.IsNullOrWhiteSpace(mail) ? upn : mail) ?? throw new OAuthSignInException("The Microsoft account has no email address.");
    }
}

/// <summary>Google OAuth 2.0 with the restricted gmail.modify scope (needs app verification for external users).</summary>
public sealed class GoogleOAuthProvider : OAuthProviderBase
{
    public const string GmailModifyScope = "https://www.googleapis.com/auth/gmail.modify";
    public const string Scopes = "openid email " + GmailModifyScope;

    private readonly OAuthClientOptions _client;

    public GoogleOAuthProvider(IHttpClientFactory http, IOptions<EmailIntakeOptions> options) : base(http) => _client = options.Value.OAuth.Google;

    public override EmailSourceType Type => EmailSourceType.Gmail;

    public override string RouteName => "google";

    public override bool IsConfigured => _client.IsConfigured;

    protected override OAuthClientOptions Client => _client;

    protected override string RequiredScope => "gmail.modify";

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

    public override async Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var profile = await GetJsonAsync("https://gmail.googleapis.com/gmail/v1/users/me/profile", accessToken, cancellationToken);
        return profile.TryGetProperty("emailAddress", out var e) && !string.IsNullOrWhiteSpace(e.GetString())
            ? e.GetString()!
            : throw new OAuthSignInException("The Google account has no Gmail mailbox.");
    }

    public override async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        using var response = await CreateClient().PostAsync("https://oauth2.googleapis.com/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }), cancellationToken);
    }
}
