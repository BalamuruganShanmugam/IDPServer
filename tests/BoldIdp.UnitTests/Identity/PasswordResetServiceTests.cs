using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class PasswordResetServiceTests
{
    private const string OldPassword = "OldPassw0rd";
    private const string NewPassword = "NewPassw0rd";

    private readonly FixedClock _clock = new(Now);
    private readonly InMemoryTenantUserRepository _users = new();
    private readonly InMemoryAuthSessionStore _sessions = new();
    private readonly InMemoryAdminAuditEventRepository _events = new();
    private readonly InMemoryInvitationOutbox _outbox = new();
    private readonly SecureTokenService _tokens = new();
    private readonly Pbkdf2PasswordHasher _hasher = new(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));
    private readonly PasswordResetService _resets;
    private readonly UserAdministrationService _admin;
    private readonly AdminActor _adminActor = new(Guid.NewGuid(), "Asha Verma");

    public PasswordResetServiceTests()
    {
        var tenant = new DefaultTenantProvider();
        var audit = new AdminAuditLog(_events, tenant, _clock, NullLogger<AdminAuditLog>.Instance);
        var sender = new LoggingInvitationEmailSender(_outbox, NullLogger<LoggingInvitationEmailSender>.Instance);
        var settings = Options.Create(new IdentitySettings { InvitationBaseUrl = "https://idp.example" });
        var gate = new UserMutationGate();
        _resets = new PasswordResetService(_users, _sessions, _hasher, _tokens, sender, audit, gate, tenant, settings, _clock, NullLogger<PasswordResetService>.Instance);
        _admin = new UserAdministrationService(_users, _sessions, _tokens, sender, new NoSchemas(), audit, gate, tenant, settings, _clock, NullLogger<UserAdministrationService>.Instance);
    }

    private sealed class NoSchemas : ISchemaOptionsSource
    {
        public Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SchemaOption>>(Array.Empty<SchemaOption>());
    }

    private async Task<TenantUser> SeedAsync(string email = "asha@contoso.example")
    {
        var user = TenantUser.CreateActive(Tenant, "Asha Verma", email, new[] { Role(UserRole.ManualReviewOperator) }, _hasher.Hash(OldPassword), Now);
        await _users.SaveAsync(user);
        return user;
    }

    private string TokenSentTo(string email) =>
        QueryHelpers.ParseQuery(new Uri(_outbox.LatestFor(email)!.AcceptUrl).Query)["token"].ToString();

    private async Task<IReadOnlyList<string>> ActionsAsync() =>
        (await _events.ListAsync(Tenant, null, 1, 100)).Items.Select(e => e.Action).ToArray();

    [Fact]
    public async Task Request_Emails_A_One_Hour_Reset_Link()
    {
        await SeedAsync();
        await _resets.RequestAsync(" ASHA@contoso.example ");

        var email = _outbox.LatestFor("asha@contoso.example")!;
        Assert.Equal("Reset your Bold IDP password", email.Subject);
        Assert.StartsWith("https://idp.example/reset-password?token=", email.AcceptUrl);
        Assert.Equal(Now.AddHours(1), email.ExpiresOn);
        Assert.Contains("We received a request to reset your Bold IDP password.", email.Body);
        Assert.Contains("Password Reset Requested", await ActionsAsync());
    }

    [Fact]
    public async Task Request_For_Unknown_Invited_Or_Disabled_Users_Sends_Nothing_And_Does_Not_Throw()
    {
        await _resets.RequestAsync("nobody@contoso.example");
        await _resets.RequestAsync("");

        var invited = TenantUser.CreateInvited(Tenant, "Ivy", "ivy@contoso.example", new[] { Role(UserRole.DocumentProcessor) }, Now);
        invited.IssueInvitation("h", Now);
        await _users.SaveAsync(invited);
        await _resets.RequestAsync("ivy@contoso.example");

        var disabled = await SeedAsync("dis@contoso.example");
        disabled.Disable(Now);
        await _users.SaveAsync(disabled);
        await _resets.RequestAsync("dis@contoso.example");

        Assert.Empty(_outbox.All);
    }

    [Fact]
    public async Task Repeated_Requests_Within_A_Minute_Send_One_Email()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        await _resets.RequestAsync("asha@contoso.example");
        Assert.Single(_outbox.All);

        _clock.Now = Now.AddMinutes(2);
        await _resets.RequestAsync("asha@contoso.example");
        Assert.Equal(2, _outbox.All.Count);
    }

    [Fact]
    public async Task Reset_Sets_The_New_Password_Signs_Out_Everywhere_And_Uses_Up_The_Link()
    {
        var user = await SeedAsync();
        var session = new AuthSession(Guid.NewGuid(), Tenant, user.Id, "s1", Now, Now.AddHours(8), false);
        await _sessions.SaveAsync(session);
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");

        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
        var response = await _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = NewPassword, ConfirmPassword = NewPassword });

        Assert.Equal("asha@contoso.example", response.Email);
        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.True(_hasher.Verify(NewPassword, stored.PasswordHash!));
        Assert.False(_hasher.Verify(OldPassword, stored.PasswordHash!));
        Assert.True((await _sessions.FindByTokenHashAsync("s1"))!.Revoked);
        Assert.Equal("Invalid", (await _resets.InspectAsync(token)).Status);
        Assert.Contains("Password Reset Completed", await ActionsAsync());
    }

    [Fact]
    public async Task Expired_Link_Is_Reported_And_Rejected()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");
        _clock.Now = Now.AddMinutes(61);

        Assert.Equal("Expired", (await _resets.InspectAsync(token)).Status);
        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = NewPassword, ConfirmPassword = NewPassword }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.PasswordResetInvalid) }, ex.Errors.ToArray());
    }

    [Fact]
    public async Task Weak_Or_Mismatched_Passwords_Return_Field_Errors_And_Keep_The_Link()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");

        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = "short", ConfirmPassword = "other" }));
        Assert.Equal(new[] { "password", "confirmPassword" }, ex.Errors.Select(e => e.Field).ToArray());
        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
    }

    [Fact]
    public async Task Unknown_Token_Is_Invalid()
    {
        Assert.Equal("Invalid", (await _resets.InspectAsync("nope")).Status);
        Assert.Equal("Invalid", (await _resets.InspectAsync(" ")).Status);
        await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = "nope", Password = NewPassword, ConfirmPassword = NewPassword }));
    }

    [Fact]
    public async Task Admin_Reset_Emails_A_24_Hour_Link_Naming_The_Admin()
    {
        var user = await SeedAsync();
        var result = await _admin.SendPasswordResetAsync(user.Id, _adminActor);

        Assert.Equal("NotConfigured", result.Delivery);
        Assert.Equal(Now.AddHours(24), result.ExpiresOn);
        Assert.Contains("Asha Verma started a password reset for your Bold IDP account.", _outbox.LatestFor("asha@contoso.example")!.Body);
        Assert.Contains("Password Reset By Admin", await ActionsAsync());
        Assert.True(_hasher.Verify(OldPassword, (await _users.GetAsync(Tenant, user.Id))!.PasswordHash!));
    }

    [Fact]
    public async Task Admin_Copy_Reset_Link_Works_And_Replaces_Older_Links()
    {
        var user = await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var older = TokenSentTo("asha@contoso.example");

        var link = await _admin.CreatePasswordResetLinkAsync(user.Id, _adminActor);
        var token = QueryHelpers.ParseQuery(new Uri(link.AcceptUrl).Query)["token"].ToString();

        Assert.StartsWith("https://idp.example/reset-password?token=", link.AcceptUrl);
        Assert.Equal("Invalid", (await _resets.InspectAsync(older)).Status);
        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
    }

    [Fact]
    public async Task Admin_Reset_For_An_Invited_User_Is_A_Conflict()
    {
        var invited = TenantUser.CreateInvited(Tenant, "Ivy", "ivy@contoso.example", new[] { Role(UserRole.DocumentProcessor) }, Now);
        invited.IssueInvitation("h", Now);
        await _users.SaveAsync(invited);
        var ex = await Assert.ThrowsAsync<UserConflictException>(() => _admin.SendPasswordResetAsync(invited.Id, _adminActor));
        Assert.Equal(UserMessages.ResetOnlyActive, ex.Message);
        await Assert.ThrowsAsync<UserNotFoundException>(() => _admin.CreatePasswordResetLinkAsync(Guid.NewGuid(), _adminActor));
    }
}
