using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Token endpoint answer. <see cref="RefreshToken"/> is null when the provider keeps the old one. <see cref="IdToken"/> is the
/// OpenID Connect id token when one was returned; the IMAP providers read the signed-in address from it.
/// </summary>
public sealed record OAuthTokenResult(string AccessToken, int ExpiresInSeconds, string? RefreshToken, string Scopes, string? IdToken = null)
{
    public override string ToString() => $"OAuthTokenResult(expires in {ExpiresInSeconds}s)";
}

/// <summary>Microsoft identity platform or Google OAuth 2.0 (authorization code flow with PKCE, S-009C v1.1 §3).</summary>
public interface IMailboxOAuthProvider
{
    EmailSourceType Type { get; }

    /// <summary>Route segment: "microsoft" or "google".</summary>
    string RouteName { get; }

    bool IsConfigured { get; }

    string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri);

    Task<OAuthTokenResult> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken = default);

    /// <summary>Throws <see cref="MailboxAuthenticationException"/> when the refresh token is rejected, <see cref="MailboxTransientException"/> on outages.</summary>
    Task<OAuthTokenResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);

    /// <summary>The signed-in email address.</summary>
    Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// The signed-in email address from the code exchange. Defaults to <see cref="GetAccountAsync(string, CancellationToken)"/>;
    /// providers whose access token cannot read a profile (IMAP tokens) read the id token instead.
    /// </summary>
    Task<string> GetAccountAsync(OAuthTokenResult tokens, CancellationToken cancellationToken = default) => GetAccountAsync(tokens.AccessToken, cancellationToken);

    /// <summary>Best effort; failures are ignored by the caller.</summary>
    Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default);
}

public sealed record OAuthPendingSignIn(string State, Guid TenantId, EmailSourceType Type, string CodeVerifier, string ClientOrigin, DateTimeOffset CreatedOn);

/// <summary>Status is Pending, Completed or Failed.</summary>
public sealed record OAuthSignInResult(string Status, Guid? ConnectionId, string? Account, string? Error)
{
    public static readonly OAuthSignInResult Pending = new("Pending", null, null, null);

    public static OAuthSignInResult Failed(string error) => new("Failed", null, null, error);
}

public sealed record OAuthStartResult(string AuthorizationUrl, string State);

/// <summary>Short-lived sign-in state (10 minutes, single use). One server instance; a shared store is needed for several.</summary>
public interface IOAuthStateStore
{
    void Add(OAuthPendingSignIn pending);

    /// <summary>Removes and returns the pending sign-in, or null when unknown or expired.</summary>
    OAuthPendingSignIn? Take(string state);

    void Complete(string state, Guid tenantId, OAuthSignInResult result);

    /// <summary>Pending while the user is still in the popup; null when the state is unknown, expired or of another tenant.</summary>
    OAuthSignInResult? GetResult(Guid tenantId, string state);
}

public sealed class OAuthSignInException : Exception
{
    public OAuthSignInException(string message) : base(message) { }
}

/// <summary>Popup sign-in: start, provider callback and result polling (S-009C v1.1 §3).</summary>
public sealed class MailboxOAuthService
{
    public const string CallbackPathTemplate = "/api/v1/email-sources/oauth/{0}/callback";

    private readonly IReadOnlyList<IMailboxOAuthProvider> _providers;
    private readonly IOAuthStateStore _states;
    private readonly IMailboxConnectionStore _connections;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<MailboxOAuthService> _logger;

    public MailboxOAuthService(
        IEnumerable<IMailboxOAuthProvider> providers,
        IOAuthStateStore states,
        IMailboxConnectionStore connections,
        ITenantProvider tenant,
        TimeProvider clock,
        IOptions<EmailIntakeOptions> options,
        ILogger<MailboxOAuthService> logger)
    {
        _providers = providers.ToArray();
        _states = states;
        _connections = connections;
        _tenant = tenant;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public bool IsLive => string.Equals(_options.ConnectorMode, EmailIntakeOptions.LiveMode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Providers set to read-only access (EmailIntake:OAuth:Microsoft:ReadOnly).</summary>
    public IReadOnlyList<string> ReadOnlyProviders() =>
        _options.OAuth.Microsoft.ReadOnly ? new[] { EmailSourceType.Microsoft365.ToString() } : Array.Empty<string>();

    /// <summary>Which providers can sign in (configured client id and secret).</summary>
    public IReadOnlyDictionary<string, bool> ProviderStatus() =>
        Enum.GetValues<EmailSourceType>().ToDictionary(t => t.ToString(), t => IsLive && _providers.Any(p => p.Type == t && p.IsConfigured));

    public OAuthStartResult Start(string providerRoute, string clientOrigin, IReadOnlyCollection<string> allowedOrigins)
    {
        if (!IsLive)
        {
            throw new OAuthSignInException("Real sign-in is off. Set EmailIntake:ConnectorMode to Live.");
        }

        var provider = Find(providerRoute);
        if (!provider.IsConfigured)
        {
            throw new OAuthSignInException($"{provider.Type} sign-in is not configured. Add the client id and secret (see docs/integrations/email-sign-in-setup.md).");
        }

        var origin = (clientOrigin ?? string.Empty).Trim().TrimEnd('/');
        if (!allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            throw new OAuthSignInException("This client origin is not allowed. Set App:PublicUrl to the address of the web app, or add it to Cors:AllowedOrigins.");
        }

        if (string.IsNullOrWhiteSpace(_options.OAuth.RedirectBaseUrl))
        {
            throw new OAuthSignInException("Set App:PublicUrl to the address of the web app. Microsoft and Google return to it after the sign-in.");
        }

        var state = RandomToken();
        var verifier = RandomToken();
        _states.Add(new OAuthPendingSignIn(state, _tenant.GetTenantId(), provider.Type, verifier, origin, _clock.GetUtcNow()));
        return new OAuthStartResult(provider.BuildAuthorizationUrl(state, CodeChallenge(verifier), RedirectUri(provider.RouteName)), state);
    }

    /// <summary>Handles the provider redirect. Returns the result and the client origin to notify (null when the state is unknown).</summary>
    public async Task<(OAuthSignInResult Result, string? ClientOrigin)> HandleCallbackAsync(string providerRoute, string? code, string? state, string? error, string? errorDescription, CancellationToken cancellationToken = default)
    {
        var pending = string.IsNullOrWhiteSpace(state) ? null : _states.Take(state);
        if (pending is null)
        {
            return (OAuthSignInResult.Failed("The sign-in expired or was already used. Close this window and try again."), null);
        }

        // Keep reporting "Pending" while the provider exchange runs (the pending entry was just taken), so polling clients keep waiting.
        _states.Complete(pending.State, pending.TenantId, OAuthSignInResult.Pending);
        var result = OAuthSignInResult.Failed("Sign-in could not be completed on the server. Check the server log.");

        // The provider exchange must not stop when the popup closes, so the request's cancellation token is not used.
        cancellationToken = CancellationToken.None;
        try
        {
            var provider = Find(providerRoute);
            if (provider.Type != pending.Type)
            {
                result = OAuthSignInResult.Failed("The sign-in provider does not match.");
            }
            else if (!string.IsNullOrWhiteSpace(error))
            {
                result = OAuthSignInResult.Failed(error == "access_denied" ? "Access was not granted." : $"Sign-in failed: {errorDescription ?? error}");
            }
            else if (string.IsNullOrWhiteSpace(code))
            {
                result = OAuthSignInResult.Failed("Sign-in did not return a code.");
            }
            else
            {
                var tokens = await provider.ExchangeCodeAsync(code, pending.CodeVerifier, RedirectUri(provider.RouteName), cancellationToken);
                if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
                {
                    result = OAuthSignInResult.Failed("The provider did not grant offline access, so background checks would stop. Remove the app's access in your account settings and sign in again.");
                }
                else
                {
                    var account = await provider.GetAccountAsync(tokens, cancellationToken);
                    var connection = new MailboxConnection(Guid.NewGuid(), pending.TenantId, pending.Type, account, tokens.RefreshToken, tokens.Scopes, _clock.GetUtcNow(), _clock.GetUtcNow());
                    await _connections.SaveAsync(connection, cancellationToken);
                    _logger.LogInformation("Mailbox connection {ConnectionId} ({Type}) signed in.", connection.Id, connection.Type);
                    result = new OAuthSignInResult("Completed", connection.Id, account, null);
                }
            }
        }
        catch (Exception ex) when (ex is MailboxAuthenticationException or MailboxTransientException or MailboxAccessException or OAuthSignInException or HttpRequestException)
        {
            _logger.LogWarning("Mailbox sign-in for {Type} failed: {Reason}", pending.Type, ex.GetType().Name);
            result = OAuthSignInResult.Failed(ex.Message);
        }
        catch (OperationCanceledException ex)
        {
            // HttpClient timeouts surface as TaskCanceledException: usually the server cannot reach Google/Microsoft (proxy or firewall).
            _logger.LogError(ex, "Mailbox sign-in for {Type} timed out talking to the provider.", pending.Type);
            result = OAuthSignInResult.Failed("The server could not reach the sign-in service in time. Check that the server can open https://oauth2.googleapis.com and https://login.microsoftonline.com (proxy or firewall).");
        }
        catch (Exception ex)
        {
            // Anything unexpected (storage, encryption, timeouts) must still produce a result, or the client only sees "expired".
            _logger.LogError(ex, "Mailbox sign-in for {Type} failed unexpectedly.", pending.Type);
            result = OAuthSignInResult.Failed($"Sign-in could not be completed on the server ({ex.GetType().Name}: {ex.Message}).");
        }

        _states.Complete(pending.State, pending.TenantId, result);
        return (result, pending.ClientOrigin);
    }

    public OAuthSignInResult? GetResult(string state) => _states.GetResult(_tenant.GetTenantId(), state);

    public string RedirectUri(string route) =>
        (_options.OAuth.RedirectBaseUrl ?? string.Empty).TrimEnd('/') + string.Format(System.Globalization.CultureInfo.InvariantCulture, CallbackPathTemplate, route);

    private IMailboxOAuthProvider Find(string route) =>
        _providers.FirstOrDefault(p => string.Equals(p.RouteName, route, StringComparison.OrdinalIgnoreCase))
        ?? throw new OAuthSignInException($"Unknown sign-in provider '{route}'.");

    private static string RandomToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string CodeChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Live access: loads the signed-in connection and keeps a short-lived access token per connection in memory.</summary>
public sealed class LiveMailboxAccess : IMailboxAccess
{
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    private readonly IMailboxConnectionStore _connections;
    private readonly IReadOnlyList<IMailboxOAuthProvider> _providers;
    private readonly TimeProvider _clock;
    private readonly ILogger<LiveMailboxAccess> _logger;
    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset Expires)> _tokens = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _refreshLocks = new();

    public LiveMailboxAccess(IMailboxConnectionStore connections, IEnumerable<IMailboxOAuthProvider> providers, TimeProvider clock, ILogger<LiveMailboxAccess> logger)
    {
        _connections = connections;
        _providers = providers.ToArray();
        _clock = clock;
        _logger = logger;
    }

    public string Mode => EmailIntakeOptions.LiveMode;

    public async Task<MailboxCredential> ResolveAsync(Guid tenantId, EmailSourceType type, string? account, Guid? connectionId, CancellationToken cancellationToken = default)
    {
        if (connectionId is null)
        {
            throw new MailboxAuthenticationException("Sign in first.");
        }

        var connection = await _connections.GetAsync(tenantId, connectionId.Value, cancellationToken)
            ?? throw new MailboxAuthenticationException("The sign-in was not found. Sign in again.");
        if (connection.Type != type)
        {
            throw new MailboxAuthenticationException("The signed-in account belongs to another mailbox type.");
        }

        return await TokenAsync(connection, cancellationToken);
    }

    public Task<MailboxCredential> GetCredentialAsync(EmailSource source, CancellationToken cancellationToken = default) =>
        ResolveAsync(source.TenantId, source.Type, source.Account, source.ConnectionId, cancellationToken);

    public async Task ReleaseAsync(Guid tenantId, Guid? connectionId, CancellationToken cancellationToken = default)
    {
        if (connectionId is null)
        {
            return;
        }

        var connection = await _connections.GetAsync(tenantId, connectionId.Value, cancellationToken);
        _tokens.TryRemove(connectionId.Value, out _);
        if (connection is null)
        {
            return;
        }

        await _connections.DeleteAsync(tenantId, connection.Id, cancellationToken);
        try
        {
            await Provider(connection.Type).RevokeAsync(connection.RefreshToken, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Revoking mailbox connection {ConnectionId} failed; it was removed locally.", connection.Id);
        }
    }

    private async Task<MailboxCredential> TokenAsync(MailboxConnection connection, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        if (_tokens.TryGetValue(connection.Id, out var cached) && cached.Expires - Skew > now)
        {
            return new MailboxCredential(connection.Account, cached.Token);
        }

        var gate = _refreshLocks.GetOrAdd(connection.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_tokens.TryGetValue(connection.Id, out cached) && cached.Expires - Skew > _clock.GetUtcNow())
            {
                return new MailboxCredential(connection.Account, cached.Token);
            }

            var refreshed = await Provider(connection.Type).RefreshAsync(connection.RefreshToken, cancellationToken);
            _tokens[connection.Id] = (refreshed.AccessToken, _clock.GetUtcNow().AddSeconds(Math.Max(60, refreshed.ExpiresInSeconds)));

            // Microsoft rotates refresh tokens; keep the newest so the connection never ages out while it is used.
            var rotated = !string.IsNullOrWhiteSpace(refreshed.RefreshToken) && refreshed.RefreshToken != connection.RefreshToken;
            await _connections.SaveAsync(connection with
            {
                RefreshToken = rotated ? refreshed.RefreshToken! : connection.RefreshToken,
                LastRefreshedOn = _clock.GetUtcNow()
            }, cancellationToken);
            return new MailboxCredential(connection.Account, refreshed.AccessToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private IMailboxOAuthProvider Provider(EmailSourceType type) =>
        _providers.FirstOrDefault(p => p.Type == type) ?? throw new MailboxAuthenticationException($"{type} sign-in is not configured.");
}
