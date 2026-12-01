# S-010-IMPL Server (bold-idp-server) — Part 8 of 8: Integration tests

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 8 creates the API tests. They run the API through `WebApplicationFactory<Program>` in Development (bootstrap administrator john@bold-idp.local / demo1234).

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `tests/BoldIdp.IntegrationTests/IdentityTestClient.cs` | CREATE | 80 |
| 2 | `tests/BoldIdp.IntegrationTests/IdentityRegistrationTests.cs` | CREATE | 51 |
| 3 | `tests/BoldIdp.IntegrationTests/AdminAuditLogsApiTests.cs` | CREATE | 56 |
| 4 | `tests/BoldIdp.IntegrationTests/UsersApiTests.cs` | CREATE | 187 |
| 5 | `tests/BoldIdp.IntegrationTests/AuthApiTests.cs` | CREATE | 269 |
| 6 | `tests/BoldIdp.IntegrationTests/SchemaAuditApiTests.cs` | CREATE | 77 |

---

### 1. CREATE `tests/BoldIdp.IntegrationTests/IdentityTestClient.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **80 lines**.

~~~~csharp
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Shared helpers for identity integration tests. Development bootstrap admin: john@bold-idp.local / demo1234.</summary>
internal static class IdentityTestClient
{
    public const string AdminEmail = "john@bold-idp.local";
    public const string AdminPassword = "demo1234";
    public const string NewUserPassword = "Passw0rd1";

    public static string UniqueEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@contoso.example";

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    public static async Task<JsonElement> LoginAsync(HttpClient client, string email = AdminEmail, string password = AdminPassword)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    public static async Task<string> LoginTokenAsync(HttpClient client, string email = AdminEmail, string password = AdminPassword) =>
        (await LoginAsync(client, email, password)).GetProperty("accessToken").GetString()!;

    public static HttpRequestMessage Authed(HttpMethod method, string url, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    /// <summary>Development placeholder identity (X-User-* headers), as the other integration tests use.</summary>
    public static HttpRequestMessage Placeholder(HttpMethod method, string url, object? body = null, string? permissions = null, string? userId = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", userId ?? Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Name", "Test Admin");
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    public static string TokenFromAcceptUrl(string acceptUrl) =>
        QueryHelpers.ParseQuery(new Uri(acceptUrl).Query)["token"].ToString();

    /// <summary>The raw invitation token most recently sent to that email.</summary>
    public static string LatestInvitationToken(WebApplicationFactory<Program> factory, string email) =>
        TokenFromAcceptUrl(factory.Services.GetRequiredService<InMemoryInvitationOutbox>().LatestFor(email)!.AcceptUrl);

    /// <summary>Admin invites a user with one role (allSchemas = true). Returns the new user id.</summary>
    public static async Task<Guid> InviteAsync(HttpClient client, string adminToken, string name, string email, string role)
    {
        var created = await client.SendAsync(Authed(HttpMethod.Post, "/api/v1/admin/users", adminToken,
            new { name, email, roles = new[] { new { role, allSchemas = true, schemaIds = Array.Empty<string>() } } }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    /// <summary>Admin invites a user with one role (allSchemas = true), the user accepts. Returns the new user id.</summary>
    public static async Task<Guid> InviteAndAcceptAsync(WebApplicationFactory<Program> factory, HttpClient client, string adminToken, string name, string email, string role)
    {
        var id = await InviteAsync(client, adminToken, name, email, role);
        var token = LatestInvitationToken(factory, email);
        var accepted = await client.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token, password = NewUserPassword, confirmPassword = NewUserPassword });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        return id;
    }
}
~~~~

---

### 2. CREATE `tests/BoldIdp.IntegrationTests/IdentityRegistrationTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **51 lines**.

~~~~csharp
using BoldIdp.Application.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class IdentityRegistrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public IdentityRegistrationTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public void Identity_Services_Are_Registered()
    {
        var services = _factory.Services;
        Assert.NotNull(services.GetService<ITenantUserRepository>());
        Assert.NotNull(services.GetService<IAuthSessionStore>());
        Assert.NotNull(services.GetService<IUserPasswordHasher>());
        Assert.NotNull(services.GetService<ISecureTokenService>());
        Assert.NotNull(services.GetService<IInvitationEmailSender>());
        Assert.NotNull(services.GetService<InMemoryInvitationOutbox>());
        Assert.NotNull(services.GetService<UserMutationGate>());
        using var scope = services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetService<ISchemaOptionsSource>());
    }

    [Fact]
    public void Development_Settings_Are_Bound()
    {
        var settings = _factory.Services.GetRequiredService<IOptions<IdentitySettings>>().Value;
        Assert.True(settings.AllowPlaceholderAuthentication);
        Assert.Equal("john@bold-idp.local", settings.BootstrapAdmin.Email);
        Assert.Equal("http://localhost:5173", settings.EffectiveInvitationBaseUrl);
    }

    [Fact]
    public async Task Schema_Options_Come_From_The_Catalog()
    {
        using var scope = _factory.Services.CreateScope();
        var options = await scope.ServiceProvider.GetRequiredService<ISchemaOptionsSource>().ListAsync();
        Assert.All(options, o =>
        {
            Assert.False(string.IsNullOrWhiteSpace(o.Id));
            Assert.False(string.IsNullOrWhiteSpace(o.Name));
        });
    }
}
~~~~

---

### 3. CREATE `tests/BoldIdp.IntegrationTests/AdminAuditLogsApiTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **56 lines**.

~~~~csharp
using System.Net;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

public sealed class AdminAuditLogsApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public AdminAuditLogsApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task WriteAsync(string action, AuditTarget target, string? details)
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AdminAuditLog>().WriteAsync(action, new AdminActor(Guid.NewGuid(), "Asha Verma"), target, details);
    }

    [Fact]
    public async Task Lists_Events_Newest_First()
    {
        await WriteAsync(AdminAuditActions.UserCreated, new AuditTarget("User", Guid.NewGuid().ToString(), "Marco"), null);
        await WriteAsync(AdminAuditActions.RoleAssigned, new AuditTarget("User", Guid.NewGuid().ToString(), "Marco"), "Schema Designer");

        var response = await _factory.CreateClient().SendAsync(Placeholder(HttpMethod.Get, "/api/v1/admin/audit-logs"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = await JsonAsync(response);
        var first = root.GetProperty("items")[0];
        Assert.Equal("Role Assigned", first.GetProperty("action").GetString());
        Assert.Equal("Schema Designer", first.GetProperty("details").GetString());
        Assert.Equal("User", first.GetProperty("category").GetString());
        Assert.True(root.GetProperty("total").GetInt32() >= 2);
        Assert.Equal(1, root.GetProperty("page").GetInt32());
        Assert.Equal(50, root.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task Filters_By_Category()
    {
        await WriteAsync(AdminAuditActions.LoginFailure, AuditTarget.None, "Unknown email");
        var root = await JsonAsync(await _factory.CreateClient().SendAsync(Placeholder(HttpMethod.Get, "/api/v1/admin/audit-logs?category=Security")));
        var items = root.GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.Equal("Security", i.GetProperty("category").GetString()));
    }

    [Fact]
    public async Task Requires_Admin_Audit_Permission()
    {
        var response = await _factory.CreateClient().SendAsync(Placeholder(HttpMethod.Get, "/api/v1/admin/audit-logs", permissions: "Review.Read"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
~~~~

---

### 4. CREATE `tests/BoldIdp.IntegrationTests/UsersApiTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **187 lines**.

~~~~csharp
using System.Net;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

/// <summary>No test in this class may create another Active TenantAdmin (the last-admin tests rely on John being the only one).</summary>
public sealed class UsersApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public UsersApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, string? permissions = null, string? userId = null) =>
        _factory.CreateClient().SendAsync(Placeholder(method, url, body, permissions, userId));

    private static object NewUserBody(string name, string email, string role = "ProcessingSupervisor") =>
        new { name, email, roles = new[] { new { role, allSchemas = true, schemaIds = Array.Empty<string>() } } };

    private async Task<TenantUser> SeedActiveAsync(string name)
    {
        var user = TenantUser.CreateActive(DefaultTenant.Id, name, UniqueEmail("active"),
            new[] { new RoleAssignment(UserRole.DocumentProcessor, true, Array.Empty<string>()) }, "x", DateTimeOffset.UtcNow);
        await _factory.Services.GetRequiredService<ITenantUserRepository>().SaveAsync(user);
        return user;
    }

    private async Task<string> JohnIdAsync()
    {
        var list = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/v1/admin/users"));
        return list.EnumerateArray().Single(u => u.GetProperty("email").GetString() == AdminEmail).GetProperty("id").GetString()!;
    }

    private static List<(string Field, string Message)> Errors(JsonElement problem) =>
        problem.GetProperty("errors").EnumerateArray().Select(e => (e.GetProperty("field").GetString()!, e.GetProperty("message").GetString()!)).ToList();

    [Fact]
    public async Task Bootstrap_Admin_Is_Listed_As_Active_Tenant_Admin()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/admin/users");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var john = (await JsonAsync(response)).EnumerateArray().Single(u => u.GetProperty("email").GetString() == AdminEmail);
        Assert.Equal("Active", john.GetProperty("status").GetString());
        Assert.Equal("TenantAdmin", john.GetProperty("roles")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Create_Returns_201_Invited_User()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody("Marco Ortiz", UniqueEmail("create")));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var user = await JsonAsync(response);
        Assert.Equal("Invited", user.GetProperty("status").GetString());
        Assert.Contains("ResendInvite", user.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()!));
        Assert.EndsWith(user.GetProperty("id").GetString()!, response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Create_Invalid_Returns_Field_Errors()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/admin/users", new { name = "", email = "", roles = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var problem = await JsonAsync(response);
        Assert.Equal("UserInvalid", problem.GetProperty("title").GetString());
        var errors = Errors(problem);
        Assert.Contains(("general", "Enter name and email on General tab"), errors);
        Assert.Contains(("roles", "Pick at least one role"), errors);
    }

    [Fact]
    public async Task Create_Duplicate_Email_Returns_400()
    {
        var email = UniqueEmail("dup");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody("A", email))).StatusCode);
        var second = await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody("B", email));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains(("email", "Email already exists in this tenant"), Errors(await JsonAsync(second)));
    }

    [Fact]
    public async Task Update_Disable_Enable_Resend_Delete_Flow()
    {
        var email = UniqueEmail("flow");
        var created = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody("Flow User", email)));
        var id = created.GetProperty("id").GetString();

        var updated = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{id}", new
        {
            name = "Flow User Renamed",
            email,
            roles = new[] { new { role = "ProcessingSupervisor", allSchemas = true, schemaIds = Array.Empty<string>() } }
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("Flow User Renamed", (await JsonAsync(updated)).GetProperty("name").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{id}/resend-invitation")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{id}")).StatusCode);

        var missing = await SendAsync(HttpMethod.Get, $"/api/v1/admin/users/{id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("UserNotFound", (await JsonAsync(missing)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Invitation_Link_Returns_Accept_Url()
    {
        var created = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody("Link User", UniqueEmail("link"))));
        var response = await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{created.GetProperty("id").GetString()}/invitation-link");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var link = await JsonAsync(response);
        Assert.StartsWith("http://localhost:5173/accept-invitation?token=", link.GetProperty("acceptUrl").GetString());
    }

    [Fact]
    public async Task Disable_And_Enable_Active_User()
    {
        var user = await SeedActiveAsync("Active User");
        var disabled = await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{user.Id}/disable");
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var body = await JsonAsync(disabled);
        Assert.Equal("Disabled", body.GetProperty("status").GetString());
        Assert.Contains("Enable", body.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()!));

        var enabled = await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{user.Id}/enable");
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal("Active", (await JsonAsync(enabled)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Last_Admin_Is_Protected()
    {
        var johnId = await JohnIdAsync();
        foreach (var response in new[]
        {
            await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{johnId}/disable"),
            await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{johnId}"),
        })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var problem = await JsonAsync(response);
            Assert.Equal("UserConflict", problem.GetProperty("title").GetString());
            Assert.Equal("Cannot disable, delete, or modify the last active Tenant Administrator.", problem.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task Self_Disable_Is_Rejected()
    {
        var user = await SeedActiveAsync("Self User");
        var response = await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{user.Id}/disable", userId: user.Id.ToString());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("You cannot disable or delete your own account.", (await JsonAsync(response)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Schema_Options_Are_Returned()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/admin/users/schema-options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.All((await JsonAsync(response)).EnumerateArray().ToList(), o =>
        {
            Assert.False(string.IsNullOrEmpty(o.GetProperty("id").GetString()));
            Assert.False(string.IsNullOrEmpty(o.GetProperty("name").GetString()));
        });
    }

    [Fact]
    public async Task Audit_Log_Shows_User_Created()
    {
        var name = $"Audited {Guid.NewGuid():N}";
        await SendAsync(HttpMethod.Post, "/api/v1/admin/users", NewUserBody(name, UniqueEmail("audit")));
        var log = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/v1/admin/audit-logs?category=User&pageSize=100"));
        Assert.Contains(log.GetProperty("items").EnumerateArray().ToList(),
            i => i.GetProperty("action").GetString() == "User Created" && i.GetProperty("targetName").GetString() == name);
    }

    [Fact]
    public async Task Requires_Admin_Users_Permission() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users", permissions: "Review.Read")).StatusCode);
}
~~~~

---

### 5. CREATE `tests/BoldIdp.IntegrationTests/AuthApiTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **269 lines**.

~~~~csharp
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
~~~~

---

### 6. CREATE `tests/BoldIdp.IntegrationTests/SchemaAuditApiTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **77 lines**.

~~~~csharp
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

public sealed class SchemaAuditApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SchemaAuditApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null) =>
        _factory.CreateClient().SendAsync(Placeholder(method, url, body));

    private async Task<(string Id, string Name, string ETag, JsonElement Package)> CreatePackageAsync()
    {
        var name = $"Audit Pkg {Guid.NewGuid():N}"[..24];
        var response = await SendAsync(HttpMethod.Post, "/api/v1/schema-packages",
            new { packageName = name, description = (string?)null, documentCategory = "Invoice", businessArea = "Finance", tags = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var package = await JsonAsync(response);
        var summary = package.GetProperty("summary");
        return (summary.GetProperty("id").GetString()!, summary.GetProperty("schemaName").GetString()!, response.Headers.ETag!.Tag, package);
    }

    private async Task<List<JsonElement>> SchemaEventsAsync() =>
        (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/v1/admin/audit-logs?category=Schema&pageSize=100")))
            .GetProperty("items").EnumerateArray().ToList();

    [Fact]
    public async Task Create_Writes_Schema_Created()
    {
        var (_, name, _, _) = await CreatePackageAsync();
        Assert.Contains(await SchemaEventsAsync(), e => e.GetProperty("action").GetString() == "Schema Created" && e.GetProperty("targetName").GetString() == name);
    }

    [Fact]
    public async Task Duplicate_Writes_Schema_Cloned_With_Source()
    {
        var (id, _, _, _) = await CreatePackageAsync();
        var response = await SendAsync(HttpMethod.Post, $"/api/v1/schema-packages/{id}/duplicate", new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(await SchemaEventsAsync(), e => e.GetProperty("action").GetString() == "Schema Cloned" && e.GetProperty("details").GetString() == $"From: {id}");
    }

    [Fact]
    public async Task Save_Writes_Schema_Updated()
    {
        var (id, name, etag, package) = await CreatePackageAsync();
        var request = Placeholder(HttpMethod.Put, $"/api/v1/schema-packages/{id}/schema");
        request.Content = JsonContent.Create(package.GetProperty("schema"));
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().SendAsync(request)).StatusCode);
        Assert.Contains(await SchemaEventsAsync(), e => e.GetProperty("action").GetString() == "Schema Updated" && e.GetProperty("targetName").GetString() == name);
    }

    [Fact]
    public async Task Delete_Writes_Schema_Deleted()
    {
        var (id, name, _, _) = await CreatePackageAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"/api/v1/schema-packages/{id}?reason=test")).StatusCode);
        Assert.Contains(await SchemaEventsAsync(), e => e.GetProperty("action").GetString() == "Schema Deleted" && e.GetProperty("targetName").GetString() == name);
    }

    [Fact]
    public async Task Failed_Operation_Writes_No_Event()
    {
        var before = (await SchemaEventsAsync()).Count(e => e.GetProperty("action").GetString() == "Schema Deleted");
        var response = await SendAsync(HttpMethod.Delete, "/api/v1/schema-packages/does-not-exist");
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(before, (await SchemaEventsAsync()).Count(e => e.GetProperty("action").GetString() == "Schema Deleted"));
    }
}
~~~~

---

When every file above is done, run the checks in `README.md` section 4.
