using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class AuthServiceTests
{
    private const string Password = "Passw0rd1";

    private readonly FixedClock _clock = new(Now);
    private readonly InMemoryTenantUserRepository _users = new();
    private readonly InMemoryAuthSessionStore _sessions = new();
    private readonly InMemoryAdminAuditEventRepository _events = new();
    private readonly SecureTokenService _tokens = new();
    private readonly Pbkdf2PasswordHasher _hasher = new(1_000);
    private readonly AuthService _auth;

    public AuthServiceTests()
    {
        var tenant = new DefaultTenantProvider();
        var audit = new AdminAuditLog(_events, tenant, _clock, NullLogger<AdminAuditLog>.Instance);
        _auth = new AuthService(_users, _sessions, _hasher, _tokens, audit, new UserMutationGate(), tenant,
            _clock, NullLogger<AuthService>.Instance);
    }

    private async Task<TenantUser> SeedActiveAsync(string email = "asha@contoso.example", params UserRole[] roles)
    {
        var user = TenantUser.CreateActive(Tenant, "Asha Verma", email,
            (roles.Length == 0 ? new[] { UserRole.TenantAdmin } : roles).Select(r => Role(r)), _hasher.Hash(Password), _clock.Now);
        await _users.SaveAsync(user);
        return user;
    }

    private async Task<(TenantUser User, string Token)> SeedInvitedAsync(string email = "marco@contoso.example")
    {
        var user = TenantUser.CreateInvited(Tenant, "Marco Ortiz", email, new[] { Role(UserRole.ManualReviewOperator) }, _clock.Now);
        var token = _tokens.Create().Token;
        user.IssueInvitation(_tokens.Hash(token), _clock.Now);
        await _users.SaveAsync(user);
        return (user, token);
    }

    private Task<LoginResponse> Login(string email, string password = Password) =>
        _auth.LoginAsync(new LoginRequest { Email = email, Password = password });

    private async Task<AdminAuditEvent> LastEventAsync() => (await _events.ListAsync(Tenant, null, 1, 1)).Items.Single();

    public static TheoryData<UserRole, string[]> RolePermissions => new()
    {
        { UserRole.TenantAdmin, new[] { "Admin.Ai.Manage", "Admin.Audit.Read", "Admin.Users.Manage", "Analytics.Read", "Documents.Classify", "Documents.Upload", "Integrations.Manage", "Integrations.Read", "Review.Assign", "Review.Audit.Read", "Review.ForceUnlock", "Review.Manage", "Review.Override", "Review.Read", "Review.Work", "Schema.Manage", "Schema.Read" } },
        { UserRole.SchemaDesigner, new[] { "Analytics.Read", "Integrations.Manage", "Integrations.Read", "Schema.Manage", "Schema.Read" } },
        { UserRole.DocumentProcessor, new[] { "Documents.Classify", "Documents.Upload" } },
        { UserRole.ManualReviewOperator, new[] { "Review.Read", "Review.Work" } },
        { UserRole.ProcessingSupervisor, new[] { "Analytics.Read", "Documents.Classify", "Review.Assign", "Review.Audit.Read", "Review.Override", "Review.Read", "Review.Work" } },
    };

    [Theory]
    [MemberData(nameof(RolePermissions))]
    public void Permissions_Per_Role_Match_Master_Spec(UserRole role, string[] expected) =>
        Assert.Equal(expected, RolePermissionMap.PermissionsFor(new[] { role }).ToArray());

    [Fact]
    public void Permissions_Are_The_Union_Of_Roles() =>
        Assert.Equal(7, RolePermissionMap.PermissionsFor(new[] { UserRole.ManualReviewOperator, UserRole.SchemaDesigner }).Distinct().Count());

    [Fact]
    public void Session_User_Primary_Role_Uses_Priority()
    {
        var user = TenantUser.CreateActive(Tenant, "Dev", "dev@contoso.example",
            new[] { Role(UserRole.DocumentProcessor), Role(UserRole.ProcessingSupervisor) }, "x", Now);
        var dto = SessionUserDto.From(user);
        Assert.Equal("ProcessingSupervisor", dto.Role);
        Assert.Equal(new[] { "DocumentProcessor", "ProcessingSupervisor" }, dto.Roles.ToArray());
        Assert.Equal("Default tenant", dto.TenantName);
    }

    [Fact]
    public async Task Login_Succeeds_Creates_Session_And_Audits()
    {
        await SeedActiveAsync();
        var response = await Login("asha@contoso.example");

        Assert.Equal(43, response.AccessToken.Length);
        Assert.Equal(Now.AddHours(8), response.ExpiresOn);
        Assert.NotNull(await _sessions.FindByTokenHashAsync(_tokens.Hash(response.AccessToken)));
        Assert.Equal("Login Success", (await LastEventAsync()).Action);
    }

    [Fact]
    public async Task Login_Is_Case_Insensitive_On_Email()
    {
        await SeedActiveAsync();
        Assert.NotNull(await Login("ASHA@Contoso.Example"));
    }

    [Fact]
    public async Task Login_Moves_Accepted_User_To_Active()
    {
        var (user, token) = await SeedInvitedAsync();
        await _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = Password, ConfirmPassword = Password });
        await Login("marco@contoso.example");

        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.Equal(UserStatus.Active, stored.Status);
        Assert.Equal(Now, stored.LastLoginOn);
    }

    [Fact]
    public async Task Login_Wrong_Password_Fails_And_Audits()
    {
        await SeedActiveAsync();
        var ex = await Assert.ThrowsAsync<LoginFailedException>(() => Login("asha@contoso.example", "wrong1234"));
        Assert.Equal("Email or password is incorrect.", ex.Message);

        var e = await LastEventAsync();
        Assert.Equal("Login Failure", e.Action);
        Assert.Equal("Incorrect password", e.Details);
        Assert.Equal("Asha Verma", e.ActorName);
    }

    [Fact]
    public async Task Login_Unknown_Email_Audits_Unknown_User()
    {
        await Assert.ThrowsAsync<LoginFailedException>(() => Login("nobody@contoso.example"));
        var e = await LastEventAsync();
        Assert.Equal("Login Failure", e.Action);
        Assert.Equal("Unknown user", e.ActorName);
        Assert.Equal("", e.TargetName);
        Assert.Equal("Unknown email", e.Details);
    }

    [Fact]
    public async Task Login_Invited_Or_Disabled_User_Fails_As_Not_Active()
    {
        await SeedInvitedAsync();
        var invited = await Assert.ThrowsAsync<LoginFailedException>(() => Login("marco@contoso.example"));
        Assert.Equal(UserMessages.LoginFailed, invited.Message);
        Assert.Equal("Account not active", (await LastEventAsync()).Details);

        var active = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        active.Disable(Now);
        await _users.SaveAsync(active);
        var wrong = await Assert.ThrowsAsync<LoginFailedException>(() => Login("dis@contoso.example", "wrong1234"));
        Assert.Equal(UserMessages.LoginFailed, wrong.Message);
        Assert.Equal("Account not active", (await LastEventAsync()).Details);
    }

    [Fact]
    public async Task Login_Disabled_User_With_Correct_Password_Gets_Disabled_Message()
    {
        var user = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        user.Disable(Now);
        await _users.SaveAsync(user);

        var ex = await Assert.ThrowsAsync<LoginFailedException>(() => Login("dis@contoso.example"));
        Assert.Equal(UserMessages.AccountDisabled, ex.Message);
        Assert.Equal("Account disabled", (await LastEventAsync()).Details);
    }

    /// <summary>Counts the checks and can hold them until every expected sign-in has arrived.</summary>
    private sealed class WatchedHasher(IUserPasswordHasher inner) : IUserPasswordHasher
    {
        public int Verifications;
        public Action? DuringCheck { get; set; }
        public string Hash(string password) => inner.Hash(password);

        public bool Verify(string password, string passwordHash)
        {
            Interlocked.Increment(ref Verifications);
            DuringCheck?.Invoke();
            return inner.Verify(password, passwordHash);
        }
    }

    private AuthService With(IUserPasswordHasher hasher)
    {
        var tenant = new DefaultTenantProvider();
        return new AuthService(_users, _sessions, hasher, _tokens, new AdminAuditLog(_events, tenant, _clock, NullLogger<AdminAuditLog>.Instance),
            new UserMutationGate(), tenant, _clock, NullLogger<AuthService>.Instance);
    }

    [Theory]
    [InlineData("nobody@contoso.example")]
    [InlineData("marco@contoso.example")]
    [InlineData("dis@contoso.example")]
    [InlineData("asha@contoso.example")]
    public async Task Every_Sign_In_Does_The_Same_Password_Work(string email)
    {
        await SeedActiveAsync();
        await SeedInvitedAsync();
        var disabled = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        disabled.Disable(Now);
        await _users.SaveAsync(disabled);
        var hasher = new WatchedHasher(_hasher);

        await Assert.ThrowsAsync<LoginFailedException>(() => With(hasher).LoginAsync(new LoginRequest { Email = email, Password = "wrong1234" }));

        Assert.Equal(1, hasher.Verifications);
    }

    [Fact]
    public async Task Password_Checks_Do_Not_Wait_For_Each_Other()
    {
        await SeedActiveAsync();
        await SeedActiveAsync("ben@contoso.example", UserRole.DocumentProcessor);
        using var together = new Barrier(2);
        // Each check waits for the other one, so this only works when both run at the same time.
        var hasher = new WatchedHasher(_hasher) { DuringCheck = () => Assert.True(together.SignalAndWait(TimeSpan.FromSeconds(20))) };
        var auth = With(hasher);

        await Task.WhenAll(new[] { "asha@contoso.example", "ben@contoso.example" }
            .Select(email => Task.Run(() => auth.LoginAsync(new LoginRequest { Email = email, Password = Password }))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Change_During_The_Password_Check_Stops_The_Sign_In(bool disable)
    {
        var user = await SeedActiveAsync("ben@contoso.example", UserRole.DocumentProcessor);
        var hasher = new WatchedHasher(_hasher) { DuringCheck = () =>
        {
            if (disable)
            {
                user.Disable(Now);
            }
            else
            {
                user.IssuePasswordReset("reset-token-hash", Now, TimeSpan.FromHours(1));
                user.ResetPassword(_hasher.Hash("N3wPassword"), Now);
            }

            _users.SaveAsync(user).GetAwaiter().GetResult();
        } };

        await Assert.ThrowsAsync<LoginFailedException>(() => With(hasher).LoginAsync(new LoginRequest { Email = "ben@contoso.example", Password = Password }));
        Assert.Equal("Login Failure", (await LastEventAsync()).Action);
    }

    [Fact]
    public void Session_User_Carries_Permission_Scopes()
    {
        var user = TenantUser.CreateActive(Tenant, "Priya", "priya@contoso.example",
            new[] { new RoleAssignment(UserRole.ManualReviewOperator, false, new[] { "pkg_invoice" }), new RoleAssignment(UserRole.ProcessingSupervisor, false, new[] { "pkg_po" }) }, "x", Now);
        var dto = SessionUserDto.From(user);
        Assert.Equal(new[] { "pkg_invoice", "pkg_po" }, dto.PermissionScopes["Review.Work"].SchemaIds.ToArray());
        Assert.Equal(new[] { "pkg_po" }, dto.PermissionScopes["Review.Assign"].SchemaIds.ToArray());
    }

    [Fact]
    public async Task Login_Empty_Fields_Is_Validation_Error()
    {
        var ex = await Assert.ThrowsAsync<UserValidationException>(() => Login("", ""));
        var error = Assert.Single(ex.Errors);
        Assert.Equal("general", error.Field);
        Assert.Equal(UserMessages.LoginFailed, error.Message);
    }

    [Fact]
    public async Task Authenticate_Returns_User_For_Valid_Token()
    {
        var user = await SeedActiveAsync();
        var response = await Login("asha@contoso.example");
        var result = await _auth.AuthenticateAsync(response.AccessToken);
        Assert.Equal(user.Id, result!.Value.User.Id);
    }

    [Fact]
    public async Task Authenticate_Rejects_Expired_Revoked_Disabled_Deleted()
    {
        await SeedActiveAsync();
        var expired = await Login("asha@contoso.example");
        _clock.Now = Now.AddHours(8).AddSeconds(1);
        Assert.Null(await _auth.AuthenticateAsync(expired.AccessToken));
        _clock.Now = Now;

        var revoked = await Login("asha@contoso.example");
        var session = (await _auth.AuthenticateAsync(revoked.AccessToken))!.Value.Session;
        await _auth.LogoutAsync(session.Id);
        Assert.Null(await _auth.AuthenticateAsync(revoked.AccessToken));

        var disabledUser = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        var disabled = await Login("dis@contoso.example");
        disabledUser.Disable(Now);
        await _users.SaveAsync(disabledUser);
        Assert.Null(await _auth.AuthenticateAsync(disabled.AccessToken));

        var deletedUser = await SeedActiveAsync("del@contoso.example", UserRole.DocumentProcessor);
        var deleted = await Login("del@contoso.example");
        deletedUser.MarkDeleted(Now);
        await _users.SaveAsync(deletedUser);
        Assert.Null(await _auth.AuthenticateAsync(deleted.AccessToken));

        Assert.Null(await _auth.AuthenticateAsync("unknown-token"));
    }

    [Fact]
    public async Task Inspect_Reports_Valid_Expired_And_Invalid()
    {
        var (_, token) = await SeedInvitedAsync();

        var valid = await _auth.InspectInvitationAsync(token);
        Assert.Equal("Valid", valid.Status);
        Assert.Equal("Marco Ortiz", valid.Name);
        Assert.Equal("marco@contoso.example", valid.Email);

        _clock.Now = Now.AddDays(15);
        Assert.Equal("Expired", (await _auth.InspectInvitationAsync(token)).Status);

        var invalid = await _auth.InspectInvitationAsync(_tokens.Create().Token);
        Assert.Equal("Invalid", invalid.Status);
        Assert.Null(invalid.Name);
        Assert.Null(invalid.Email);
        Assert.Equal("Invalid", (await _auth.InspectInvitationAsync(" ")).Status);
    }

    [Fact]
    public async Task Accept_Sets_Password_And_Accepted()
    {
        var (user, token) = await SeedInvitedAsync();
        await _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = Password, ConfirmPassword = Password });

        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.Equal(UserStatus.Accepted, stored.Status);
        Assert.True(_hasher.Verify(Password, stored.PasswordHash!));
        Assert.Null(await _users.FindByInvitationTokenHashAsync(_tokens.Hash(token)));
    }

    [Fact]
    public async Task Accept_Returns_Password_Errors_Together()
    {
        var (_, token) = await SeedInvitedAsync();
        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = "short", ConfirmPassword = "other" }));
        Assert.Equal(new[]
        {
            new UserValidationError("password", UserMessages.PasswordPolicy),
            new UserValidationError("confirmPassword", UserMessages.PasswordsDoNotMatch),
        }, ex.Errors.ToArray());
    }

    [Fact]
    public async Task Accept_Expired_Or_Unknown_Token_Returns_Only_Token_Error()
    {
        var (_, token) = await SeedInvitedAsync();
        _clock.Now = Now.AddDays(15);
        var expired = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = "short", ConfirmPassword = "x" }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.InvitationInvalid) }, expired.Errors.ToArray());

        var unknown = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = "nope", Password = Password, ConfirmPassword = Password }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.InvitationInvalid) }, unknown.Errors.ToArray());
    }
}
