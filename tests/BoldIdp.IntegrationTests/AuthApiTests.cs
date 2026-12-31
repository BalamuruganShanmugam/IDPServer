using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

public sealed class AuthApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string M17 = "This invitation link is invalid or has expired. Ask your administrator to resend it.";
    private const string M18 = "Password must be at least 8 characters and contain a letter and a number.";
    private const string M19 = "Passwords do not match.";

    private readonly WebApplicationFactory<Program> _factory;

    public AuthApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<string> InspectStatusAsync(HttpClient client, string token) =>
        (await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/invitations/inspect", new { token }))).GetProperty("status").GetString()!;

    [Fact]
    public async Task Admin_Login_Returns_Token_And_Session_User()
    {
        var login = await LoginAsync(_factory.CreateClient());
        Assert.Equal(43, login.GetProperty("accessToken").GetString()!.Length);
        var user = login.GetProperty("user");
        Assert.Equal(AdminEmail, user.GetProperty("email").GetString());
        Assert.Equal("TenantAdmin", user.GetProperty("role").GetString());
        Assert.Equal(new[] { "TenantAdmin" }, user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        var permissions = user.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.Contains("Admin.Users.Manage", permissions);
        Assert.Contains("Review.Read", permissions);
        Assert.Equal("Default tenant", login.GetProperty("tenant").GetProperty("tenantName").GetString());
    }

    [Fact]
    public async Task Wrong_Password_Returns_401_Login_Failed()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = AdminEmail, password = "wrong1234" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("LoginFailed", problem.GetProperty("title").GetString());
        Assert.Equal("Email or password is incorrect.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Empty_Login_Returns_400()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("LoginInvalid", (await JsonAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Session_Returns_User_For_Bearer_Token()
    {
        var client = _factory.CreateClient();
        var token = await LoginTokenAsync(client);
        var response = await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/auth/session", token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AdminEmail, (await JsonAsync(response)).GetProperty("user").GetProperty("email").GetString());
    }

    [Fact]
    public async Task Session_Without_Bearer_Returns_401()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("NotSignedIn", (await JsonAsync(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Invalid_Bearer_Returns_401_Even_With_Placeholder_Enabled()
    {
        var response = await _factory.CreateClient().SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/users", "nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_Revokes_The_Token()
    {
        var client = _factory.CreateClient();
        var token = await LoginTokenAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Authed(HttpMethod.Post, "/api/v1/auth/logout", token))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/auth/session", token))).StatusCode);
    }

    [Fact]
    public async Task Invite_Accept_Login_Flow()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("operator");
        var id = await InviteAndAcceptAsync(_factory, client, admin, "Operator One", email, "ManualReviewOperator");

        var afterAccept = await JsonAsync(await client.SendAsync(Authed(HttpMethod.Get, $"/api/v1/admin/users/{id}", admin)));
        Assert.Equal("Accepted", afterAccept.GetProperty("status").GetString());

        var login = await LoginAsync(client, email, NewUserPassword);
        Assert.Equal(new[] { "Review.Read", "Review.Work" },
            login.GetProperty("user").GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToArray());

        var afterLogin = await JsonAsync(await client.SendAsync(Authed(HttpMethod.Get, $"/api/v1/admin/users/{id}", admin)));
        Assert.Equal("Active", afterLogin.GetProperty("status").GetString());

        var userToken = login.GetProperty("accessToken").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/users", userToken))).StatusCode);
    }

    [Fact]
    public async Task Inspect_Shows_Valid_Then_Invalid_After_Accept()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("inspect");
        await InviteAsync(client, admin, "Inspect User", email, "DocumentProcessor");
        var token = LatestInvitationToken(_factory, email);

        var info = await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/invitations/inspect", new { token }));
        Assert.Equal("Valid", info.GetProperty("status").GetString());
        Assert.Equal(email, info.GetProperty("email").GetString());

        await client.PostAsJsonAsync("/api/v1/auth/invitations/accept", new { token, password = NewUserPassword, confirmPassword = NewUserPassword });
        Assert.Equal("Invalid", await InspectStatusAsync(client, token));
    }

    [Fact]
    public async Task Accept_Bad_Password_Returns_Field_Errors()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("badpw");
        await InviteAsync(client, admin, "Bad Password", email, "DocumentProcessor");

        var response = await client.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token = LatestInvitationToken(_factory, email), password = "short", confirmPassword = "other" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("InvitationInvalid", problem.GetProperty("title").GetString());
        var errors = problem.GetProperty("errors").EnumerateArray().Select(e => (e.GetProperty("field").GetString(), e.GetProperty("message").GetString())).ToList();
        Assert.Contains(("password", M18), errors);
        Assert.Contains(("confirmPassword", M19), errors);
    }

    [Fact]
    public async Task Accept_Unknown_Token_Returns_Token_Error()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token = "unknown", password = NewUserPassword, confirmPassword = NewUserPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await JsonAsync(response)).GetProperty("errors").EnumerateArray().ToList());
        Assert.Equal("token", error.GetProperty("field").GetString());
        Assert.Equal(M17, error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Resend_Invalidates_The_Old_Link()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("resend");
        var id = await InviteAsync(client, admin, "Resend User", email, "DocumentProcessor");
        var token1 = LatestInvitationToken(_factory, email);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/admin/users/{id}/resend-invitation", admin))).StatusCode);
        var token2 = LatestInvitationToken(_factory, email);

        Assert.NotEqual(token1, token2);
        Assert.Equal("Invalid", await InspectStatusAsync(client, token1));
        Assert.Equal("Valid", await InspectStatusAsync(client, token2));
    }

    [Fact]
    public async Task Disabling_A_User_Ends_Their_Session()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("disable");
        var id = await InviteAndAcceptAsync(_factory, client, admin, "Disable Me", email, "ManualReviewOperator");
        var userToken = await LoginTokenAsync(client, email, NewUserPassword);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/admin/users/{id}/disable", admin))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/auth/session", userToken))).StatusCode);
    }

    [Fact]
    public async Task Login_Failures_Are_Audited()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/v1/auth/login", new { email = AdminEmail, password = "wrong1234" });
        var admin = await LoginTokenAsync(client);
        var log = await JsonAsync(await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/audit-logs?category=Security", admin)));
        Assert.Contains(log.GetProperty("items").EnumerateArray().ToList(),
            i => i.GetProperty("action").GetString() == "Login Failure" && i.GetProperty("details").GetString() == "Incorrect password");
    }

    [Fact]
    public async Task Forgot_Password_Flow_Resets_The_Password()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("forgot");
        await InviteAndAcceptAsync(_factory, client, admin, "Forgot User", email, "ManualReviewOperator");
        var oldSession = await LoginTokenAsync(client, email, NewUserPassword);

        var requested = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email });
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var token = LatestInvitationToken(_factory, email);
        Assert.Equal("Valid", (await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/password-reset/inspect", new { token }))).GetProperty("status").GetString());

        var reset = await client.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "Changed123", confirmPassword = "Changed123" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/auth/session", oldSession))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = NewUserPassword })).StatusCode);
        await LoginAsync(client, email, "Changed123");

        var again = await client.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "Changed456", confirmPassword = "Changed456" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("PasswordResetInvalid", (await JsonAsync(again)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Forgot_Password_Answers_The_Same_For_Unknown_Emails()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = UniqueEmail("ghost") });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("If an account exists for that email, a password reset link has been sent.", (await JsonAsync(response)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Admin_Can_Send_Or_Copy_A_Reset_Link()
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail("adminreset");
        var id = await InviteAndAcceptAsync(_factory, client, admin, "Admin Reset", email, "DocumentProcessor");

        var sent = await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/admin/users/{id}/reset-password", admin));
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal("NotConfigured", (await JsonAsync(sent)).GetProperty("delivery").GetString());

        var link = await JsonAsync(await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/admin/users/{id}/password-reset-link", admin)));
        var token = TokenFromAcceptUrl(link.GetProperty("acceptUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password = "ByAdmin123", confirmPassword = "ByAdmin123" })).StatusCode);
        await LoginAsync(client, email, "ByAdmin123");

        var invitedId = await InviteAsync(client, admin, "Not Yet", UniqueEmail("notyet"), "DocumentProcessor");
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/admin/users/{invitedId}/reset-password", admin))).StatusCode);
    }

    [Fact]
    public async Task Placeholder_Is_Ignored_Outside_Development_Even_When_Switched_On()
    {
        using var factory = _factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Staging");
            b.UseSetting("Database:AllowInMemory", "true");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:AllowPlaceholderAuthentication"] = "true",
                ["Integrations:SecretEncryptionKey"] = Convert.ToBase64String(new byte[32]),
                ["Audit:Integrity:ActiveKeyId"] = "test",
                ["Audit:Integrity:Keys:test"] = Convert.ToBase64String(new byte[32]),
            }));
        });
        var client = factory.CreateClient();

        var anonymous = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schema-packages");
        anonymous.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonymous)).StatusCode);
    }

    [Fact]
    public void Ephemeral_Audit_Key_Is_Ignored_Outside_Development_So_The_Server_Does_Not_Start_Without_A_Key()
    {
        using var factory = _factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Staging");
            b.UseSetting("Database:AllowInMemory", "true");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Plain text: enough for the encryption setting, but no audit key is derived from it.
                ["Integrations:SecretEncryptionKey"] = "a plain text password",
                ["Audit:Integrity:AllowEphemeralKey"] = "true",
            }));
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Placeholder_Off_Requires_Bearer()
    {
        using var factory = _factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Identity:AllowPlaceholderAuthentication"] = "false" })));
        var client = factory.CreateClient();

        var anonymous = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schema-packages");
        anonymous.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonymous)).StatusCode);

        var token = await LoginTokenAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/schema-packages", token))).StatusCode);
    }
}
