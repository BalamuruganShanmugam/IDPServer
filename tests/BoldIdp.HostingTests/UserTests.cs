using BoldIdp.Application.Identity;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Users kept by Bold IDP: invited, changed, disabled, with a new password (SV-HOSTING AC-5).</summary>
public sealed class UserTests
{
    private const string Address = "10.1.2.3";
    private const string Email = "mei@example.test";

    private static readonly string FirstPassword = TestApp.AdminPassword + "a";
    private static readonly string NextPassword = TestApp.AdminPassword + "b";

    [Fact]
    public async Task A_user_is_invited_signs_in_gets_a_new_password_and_is_disabled()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp, o => o.Settings["App:PublicUrl"] = "https://app.example.test");
        var admin = await SignInAsync(app, TestApp.AdminEmail, TestApp.AdminPassword);
        var users = app.Idp.Users;
        var auth = app.Idp.Auth;

        var user = await users.CreateAsync(admin, new CreateUserRequest { Name = "Mei", Email = Email, Roles = [new RoleAssignmentDto("DocumentProcessor", true, null)] });
        var invitation = Token((await users.CreateInvitationLinkAsync(admin, user.Id)).AcceptUrl);
        Assert.Equal(Email, (await auth.InspectInvitationAsync(invitation, Address)).Email);
        await auth.AcceptInvitationAsync(invitation, FirstPassword, FirstPassword, Address);
        var mei = await SignInAsync(app, Email, FirstPassword);
        // Signed in, but not allowed to see the users.
        await Assert.ThrowsAsync<BoldIdpForbiddenException>(() => users.ListAsync(mei));

        var reset = Token((await users.CreatePasswordResetLinkAsync(admin, user.Id)).AcceptUrl);
        await auth.InspectPasswordResetAsync(reset, Address);
        var wrong = await Assert.ThrowsAsync<BoldIdpValidationException>(() => auth.ResetPasswordAsync(reset, NextPassword, "different", Address));
        Assert.NotEmpty(wrong.Errors);
        await auth.ResetPasswordAsync(reset, NextPassword, NextPassword, Address);
        mei = await SignInAsync(app, Email, NextPassword);

        await users.DisableAsync(admin, user.Id);
        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => auth.GetSessionAsync(mei));
        await users.EnableAsync(admin, user.Id);
        await users.DeleteAsync(admin, user.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => users.GetAsync(admin, user.Id));
        Assert.NotEmpty((await app.Idp.AdminAudit.ListAsync(admin)).Items);
    }

    [Fact]
    public async Task Wrong_values_and_the_last_administrator_are_refused()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);
        var admin = await SignInAsync(app, TestApp.AdminEmail, TestApp.AdminPassword);
        var me = Assert.Single(await app.Idp.Users.ListAsync(admin));

        Assert.NotEmpty((await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Users.CreateAsync(admin, new CreateUserRequest()))).Errors);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Users.DeleteAsync(admin, me.Id));
        // The same answer whether or not the address has an account.
        await app.Idp.Auth.RequestPasswordResetAsync("nobody@example.test", Address);
    }

    [Fact]
    public async Task Opening_invitations_and_password_links_is_limited_like_signing_in()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);

        for (var i = 0; i < AuthService.AttemptsPerMinute; i++) await app.Idp.Auth.InspectInvitationAsync("guess", Address);

        await Assert.ThrowsAsync<BoldIdpTooManyAttemptsException>(() => app.Idp.Auth.InspectPasswordResetAsync("guess", Address));
        await Assert.ThrowsAsync<BoldIdpTooManyAttemptsException>(() => app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, Address));
        await app.Idp.Auth.InspectInvitationAsync("guess", "10.9.9.9");
    }

    [Fact]
    public async Task Users_are_not_available_when_the_app_signs_users_in()
    {
        await using var app = await TestApp.StartAsync();

        await Assert.ThrowsAsync<BoldIdpNotAvailableException>(() => app.Idp.Users.ListAsync(TestApp.Caller(BoldIdpRole.TenantAdmin())));
        await Assert.ThrowsAsync<BoldIdpNotAvailableException>(() => app.Idp.Auth.InspectInvitationAsync("x", Address));
    }

    private static async Task<BoldIdpCaller> SignInAsync(TestApp app, string email, string password) =>
        BoldIdpCaller.FromSession((await app.Idp.Auth.LoginAsync(email, password, "10.0.0.7")).AccessToken);

    private static string Token(string link) => Uri.UnescapeDataString(link[(link.LastIndexOf('=') + 1)..]);
}
