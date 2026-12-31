using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Who may call the library: both login ways, wrong callers, and start-up settings (SV-HOSTING AC-4, AC-5, AC-6, AC-10).</summary>
public sealed class CallerTests
{
    [Fact]
    public void An_app_caller_needs_an_id_a_name_and_a_role()
    {
        var role = BoldIdpRole.ManualReviewOperator();

        Assert.Throws<ArgumentException>(() => BoldIdpCaller.FromApp(Guid.Empty, "Priya", [role]));
        Assert.Throws<ArgumentException>(() => BoldIdpCaller.FromApp(Guid.NewGuid(), " ", [role]));
        Assert.Throws<ArgumentException>(() => BoldIdpCaller.FromApp(Guid.NewGuid(), "Priya", []));
        Assert.Throws<ArgumentException>(() => BoldIdpCaller.FromApp(Guid.NewGuid(), "Priya", [role, BoldIdpRole.ManualReviewOperator("a")]));
        Assert.Throws<ArgumentException>(() => BoldIdpCaller.FromSession(""));
    }

    [Theory]
    [InlineData("Reviewer")]
    [InlineData("manualreviewoperator")]
    [InlineData("3")]
    [InlineData("")]
    public void An_unknown_role_is_refused(string key) => Assert.Throws<ArgumentException>(() => BoldIdpRole.Parse(key));

    [Fact]
    public void An_empty_schema_list_is_refused_and_does_not_become_all_schemas()
    {
        Assert.Throws<ArgumentException>(() => BoldIdpRole.ManualReviewOperator(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => BoldIdpRole.ManualReviewOperator(" "));
        Assert.Throws<ArgumentException>(() => BoldIdpRole.Parse("ManualReviewOperator", []));
        Assert.Throws<ArgumentException>(() => BoldIdpRole.Parse("TenantAdmin", ["a"]));
    }

    [Fact]
    public async Task A_missing_caller_is_refused()
    {
        await using var app = await TestApp.StartAsync();

        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Reviews.ListAsync(null!));
        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Documents.GetStatusAsync(null!, Guid.NewGuid()));
    }

    [Fact]
    public async Task When_the_app_signs_users_in_a_session_caller_and_the_login_methods_are_refused()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.App);

        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Reviews.ListAsync(BoldIdpCaller.FromSession("anything")));
        await Assert.ThrowsAsync<BoldIdpNotAvailableException>(() => app.Idp.Auth.LoginAsync("a@example.test", "x", "10.0.0.1"));
        await Assert.ThrowsAsync<BoldIdpNotAvailableException>(() => app.Idp.Auth.LogoutAsync(BoldIdpCaller.FromSession("anything")));
    }

    [Fact]
    public async Task When_Bold_IDP_signs_users_in_an_app_caller_is_refused()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);

        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Reviews.ListAsync(TestApp.Caller(BoldIdpRole.TenantAdmin())));
    }

    [Fact]
    public async Task Login_gives_a_session_that_works_until_logout()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);

        var login = await app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, "10.0.0.1");
        var caller = BoldIdpCaller.FromSession(login.AccessToken);

        Assert.Equal(TestApp.AdminEmail, (await app.Idp.Auth.GetSessionAsync(caller)).User.Email);
        Assert.Empty((await app.Idp.Reviews.ListAsync(caller)).Items);

        await app.Idp.Auth.LogoutAsync(caller);
        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Reviews.ListAsync(caller));
        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Reviews.ListAsync(BoldIdpCaller.FromSession("not-a-token")));
    }

    [Fact]
    public async Task A_disabled_user_and_a_changed_role_take_effect_on_the_next_call()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);
        var password = TestApp.AdminPassword + "-user";
        var users = app.Inner.GetRequiredService<ITenantUserRepository>();
        var user = TenantUser.CreateActive(DefaultTenant.Id, "Ravi", "ravi@example.test",
            [new RoleAssignment(UserRole.ManualReviewOperator, true, [])], app.Inner.GetRequiredService<IUserPasswordHasher>().Hash(password), DateTimeOffset.UtcNow);
        await users.SaveAsync(user);
        var admin = new AdminActor(Guid.NewGuid(), "Admin");
        var caller = BoldIdpCaller.FromSession((await app.Idp.Auth.LoginAsync(user.Email, password, "10.0.0.1")).AccessToken);
        await app.Idp.Reviews.ListAsync(caller);

        await using (var scope = app.Inner.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdministrationService>().UpdateAsync(user.Id, new UpdateUserRequest
            {
                Name = user.Name,
                Email = user.Email,
                Roles = [new RoleAssignmentDto("DocumentProcessor", true, [])]
            }, admin);
        }

        await Assert.ThrowsAsync<BoldIdpForbiddenException>(() => app.Idp.Reviews.ListAsync(caller));

        await using (var scope = app.Inner.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdministrationService>().DisableAsync(user.Id, admin);
        }

        await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Documents.GetStatusAsync(caller, Guid.NewGuid()));
    }

    [Fact]
    public async Task A_failed_login_does_not_say_why_and_attempts_are_limited_for_each_address()
    {
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp);
        const string address = "10.0.0.7";

        var wrongPassword = await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Auth.LoginAsync(TestApp.AdminEmail, "wrong", address));
        var unknownUser = await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Auth.LoginAsync("nobody@example.test", "wrong", address));
        Assert.Equal(wrongPassword.Message, unknownUser.Message);

        for (var i = 2; i < 20; i++)
        {
            await Assert.ThrowsAsync<BoldIdpSignInRequiredException>(() => app.Idp.Auth.LoginAsync("nobody@example.test", "wrong", address));
        }

        // The right password does not help either, and writing the same address in its IPv6 form is no way around the limit.
        await Assert.ThrowsAsync<BoldIdpTooManyAttemptsException>(() => app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, address));
        await Assert.ThrowsAsync<BoldIdpTooManyAttemptsException>(() => app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, "::ffff:" + address));
        await app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, "10.0.0.8");
        await Assert.ThrowsAsync<ArgumentException>(() => app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, ""));
    }

    public static TheoryData<string, string> MissingSettings() => new()
    {
        { "SignIn", nameof(BoldIdpOptions.SignIn) },
        { "Provider", nameof(BoldIdpOptions.DatabaseProvider) },
        { "UnknownProvider", nameof(BoldIdpOptions.DatabaseProvider) },
        { "InMemoryInProduction", nameof(BoldIdpOptions.DatabaseProvider) },
        { "ConnectionString", nameof(BoldIdpOptions.ConnectionString) },
        { "Key", nameof(BoldIdpOptions.SecretEncryptionKey) },
    };

    [Theory]
    [MemberData(nameof(MissingSettings))]
    public async Task The_app_does_not_start_without_a_required_setting_and_the_message_names_it(string wrong, string named)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestApp.StartAsync(
            wrong == "SignIn" ? null : BoldIdpSignIn.App,
            o =>
            {
                switch (wrong)
                {
                    case "Provider": o.DatabaseProvider = null; break;
                    case "UnknownProvider": o.DatabaseProvider = "Oracle"; break;
                    case "ConnectionString": o.DatabaseProvider = "PostgreSql"; break;
                    case "Key": o.SecretEncryptionKey = null; break;
                }
            },
            wrong == "InMemoryInProduction" ? "Production" : "Development"));

        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_before_the_app_has_started_is_refused()
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Development", DisableDefaults = true });
        builder.Services.AddBoldIdp(o =>
        {
            o.SignIn = BoldIdpSignIn.App;
            o.DatabaseProvider = "InMemory";
            o.SecretEncryptionKey = "a-key-for-this-test-only";
        });
        using var host = builder.Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Services.GetRequiredService<IBoldIdpClient>().Reviews.ListAsync(TestApp.Caller(BoldIdpRole.TenantAdmin())));
    }
}
