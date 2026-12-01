using BoldIdp.Application;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C v1.1: popup sign-in, token refresh and encrypted storage, with a scripted provider (no network).</summary>
public sealed class EmailIntakeOAuthTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly string[] Origins = { "http://localhost:5173" };

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Tenancy : ITenantProvider
    {
        public Guid GetTenantId() => Tenant;
    }

    private sealed class ScriptedProvider : IMailboxOAuthProvider
    {
        public EmailSourceType Type => EmailSourceType.Gmail;
        public string RouteName => "google";
        public bool IsConfigured { get; set; } = true;
        public string? LastVerifier { get; private set; }
        public string? RefreshToReturn { get; set; } = "refresh-1";
        public string Scopes { get; set; } = "openid email https://www.googleapis.com/auth/gmail.modify";
        public Exception? RefreshFailure { get; set; }
        public int Refreshes { get; private set; }
        public List<string> Revoked { get; } = new();

        public string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri) => $"https://accounts.example/auth?state={state}&challenge={codeChallenge}&redirect={redirectUri}";

        public Task<OAuthTokenResult> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken = default)
        {
            LastVerifier = codeVerifier;
            return Task.FromResult(new OAuthTokenResult("access-1", 3600, RefreshToReturn, Scopes));
        }

        public Task<OAuthTokenResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            Refreshes++;
            if (RefreshFailure is not null) throw RefreshFailure;
            return Task.FromResult(new OAuthTokenResult($"access-{Refreshes + 1}", 3600, "refresh-rotated", Scopes));
        }

        public Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default) => Task.FromResult("person@example.com");

        public Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            Revoked.Add(refreshToken);
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture
    {
        public Clock Clock { get; } = new();
        public ScriptedProvider Provider { get; } = new();
        public InMemoryMailboxConnectionStore Connections { get; } = new();
        public InMemoryOAuthStateStore States { get; }
        public EmailIntakeOptions Options { get; } = new() { ConnectorMode = EmailIntakeOptions.LiveMode, OAuth = new EmailIntakeOAuthOptions { RedirectBaseUrl = "https://localhost:56432/" } };

        public Fixture() => States = new InMemoryOAuthStateStore(Clock);

        public MailboxOAuthService OAuth => new(new IMailboxOAuthProvider[] { Provider }, States, Connections, new Tenancy(), Clock, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<MailboxOAuthService>.Instance);

        public LiveMailboxAccess Access { get; private set; } = null!;

        public LiveMailboxAccess NewAccess() => Access = new LiveMailboxAccess(Connections, new IMailboxOAuthProvider[] { Provider }, Clock, NullLogger<LiveMailboxAccess>.Instance);
    }


    [Fact]
    public async Task Popup_Sign_In_Stores_A_Connection_And_Reports_It_Once()
    {
        var f = new Fixture();
        var start = f.OAuth.Start("google", "http://localhost:5173/", Origins);
        Assert.Contains("redirect=https://localhost:56432/api/v1/email-sources/oauth/google/callback", start.AuthorizationUrl);
        Assert.Equal("Pending", f.OAuth.GetResult(start.State)!.Status);

        var (result, origin) = await f.OAuth.HandleCallbackAsync("google", "code-1", start.State, null, null);

        Assert.Equal("Completed", result.Status);
        Assert.Equal("person@example.com", result.Account);
        Assert.Equal("http://localhost:5173", origin);
        Assert.Contains(MailboxOAuthService.CodeChallenge(f.Provider.LastVerifier!), start.AuthorizationUrl);
        var stored = await f.Connections.GetAsync(Tenant, result.ConnectionId!.Value);
        Assert.Equal("refresh-1", stored!.RefreshToken);
        Assert.Equal("Completed", f.OAuth.GetResult(start.State)!.Status);

        var (replay, _) = await f.OAuth.HandleCallbackAsync("google", "code-1", start.State, null, null);
        Assert.Equal("Failed", replay.Status);
    }

    [Fact]
    public void Start_Rejects_Unknown_Origins_Unconfigured_Providers_And_Fake_Mode()
    {
        var f = new Fixture();
        Assert.Throws<OAuthSignInException>(() => f.OAuth.Start("google", "https://evil.example", Origins));
        f.Provider.IsConfigured = false;
        Assert.Throws<OAuthSignInException>(() => f.OAuth.Start("google", Origins[0], Origins));
        f.Provider.IsConfigured = true;
        f.Options.ConnectorMode = EmailIntakeOptions.FakeMode;
        Assert.Throws<OAuthSignInException>(() => f.OAuth.Start("google", Origins[0], Origins));
    }

    [Fact]
    public async Task Denied_Consent_Missing_Offline_Access_Or_Expired_State_Fail()
    {
        var f = new Fixture();
        var denied = f.OAuth.Start("google", Origins[0], Origins);
        Assert.Equal("Access was not granted.", (await f.OAuth.HandleCallbackAsync("google", null, denied.State, "access_denied", null)).Result.Error);

        f.Provider.RefreshToReturn = null;
        var noOffline = f.OAuth.Start("google", Origins[0], Origins);
        Assert.Equal("Failed", (await f.OAuth.HandleCallbackAsync("google", "c", noOffline.State, null, null)).Result.Status);

        f.Provider.RefreshToReturn = "r";
        var expired = f.OAuth.Start("google", Origins[0], Origins);
        f.Clock.Now = f.Clock.Now.AddMinutes(11);
        Assert.Equal("Failed", (await f.OAuth.HandleCallbackAsync("google", "c", expired.State, null, null)).Result.Status);
        Assert.Empty(await f.Connections.ListAllAsync());
    }

    [Fact]
    public async Task Access_Tokens_Are_Cached_Refreshed_And_Rotated()
    {
        var f = new Fixture();
        var connection = new MailboxConnection(Guid.NewGuid(), Tenant, EmailSourceType.Gmail, "person@example.com", "refresh-1", "s", f.Clock.Now, null);
        await f.Connections.SaveAsync(connection);
        var access = f.NewAccess();

        var first = await access.ResolveAsync(Tenant, EmailSourceType.Gmail, null, connection.Id);
        var second = await access.ResolveAsync(Tenant, EmailSourceType.Gmail, null, connection.Id);
        Assert.Equal(first.AccessToken, second.AccessToken);
        Assert.Equal(1, f.Provider.Refreshes);
        Assert.Equal("refresh-rotated", (await f.Connections.GetAsync(Tenant, connection.Id))!.RefreshToken);

        f.Clock.Now = f.Clock.Now.AddHours(1);
        await access.ResolveAsync(Tenant, EmailSourceType.Gmail, null, connection.Id);
        Assert.Equal(2, f.Provider.Refreshes);
    }

    [Fact]
    public async Task Rejected_Refresh_Or_Missing_Connection_Is_An_Authentication_Failure()
    {
        var f = new Fixture();
        var access = f.NewAccess();
        await Assert.ThrowsAsync<MailboxAuthenticationException>(() => access.ResolveAsync(Tenant, EmailSourceType.Gmail, null, Guid.NewGuid()));
        await Assert.ThrowsAsync<MailboxAuthenticationException>(() => access.ResolveAsync(Tenant, EmailSourceType.Gmail, "person@example.com", null));

        var connection = new MailboxConnection(Guid.NewGuid(), Tenant, EmailSourceType.Gmail, "person@example.com", "refresh-1", "s", f.Clock.Now, null);
        await f.Connections.SaveAsync(connection);
        f.Provider.RefreshFailure = new MailboxAuthenticationException("Sign-in expired.");
        await Assert.ThrowsAsync<MailboxAuthenticationException>(() => access.ResolveAsync(Tenant, EmailSourceType.Gmail, null, connection.Id));
        await Assert.ThrowsAsync<MailboxAuthenticationException>(() => access.ResolveAsync(Tenant, EmailSourceType.Microsoft365, null, connection.Id));
    }

    [Fact]
    public async Task Release_Revokes_And_Deletes_The_Connection()
    {
        var f = new Fixture();
        var connection = new MailboxConnection(Guid.NewGuid(), Tenant, EmailSourceType.Gmail, "person@example.com", "refresh-1", "s", f.Clock.Now, null);
        await f.Connections.SaveAsync(connection);

        await f.NewAccess().ReleaseAsync(Tenant, connection.Id);

        Assert.Equal(new[] { "refresh-1" }, f.Provider.Revoked);
        Assert.Null(await f.Connections.GetAsync(Tenant, connection.Id));
    }

    [Fact]
    public async Task File_Stores_Survive_A_Restart_And_Never_Write_The_Plain_Token()
    {
        var root = Path.Combine(Path.GetTempPath(), "boldidp-email-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new EmailIntakeStoragePaths(root);
            var protection = DataProtectionProvider.Create(new DirectoryInfo(paths.Keys));
            var connection = new MailboxConnection(Guid.NewGuid(), Tenant, EmailSourceType.Microsoft365, "ap@contoso.example", "secret-refresh-token", "Mail.ReadWrite", DateTimeOffset.UtcNow, null);
            await new FileMailboxConnectionStore(paths, protection).SaveAsync(connection);
            var source = EmailSource.Create(Tenant, EmailSourceRulesTests.Microsoft365(s => s with { ConnectionId = connection.Id }), DateTimeOffset.UtcNow);
            source.MarkNeedsAttention("Sign-in expired.", DateTimeOffset.UtcNow);
            await new FileEmailSourceRepository(paths).SaveAsync(source);

            Assert.DoesNotContain("secret-refresh-token", File.ReadAllText(Path.Combine(root, "connections.json")));

            var reloadedConnection = await new FileMailboxConnectionStore(paths, DataProtectionProvider.Create(new DirectoryInfo(paths.Keys))).GetAsync(Tenant, connection.Id);
            Assert.Equal("secret-refresh-token", reloadedConnection!.RefreshToken);
            var reloaded = await new FileEmailSourceRepository(paths).GetAsync(Tenant, source.Id);
            Assert.Equal(connection.Id, reloaded!.ConnectionId);
            Assert.Equal(EmailSourceStatus.NeedsAttention, reloaded.Status);
            Assert.Equal(AfterImportAction.MarkReadAndMove, reloaded.AfterImport);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
