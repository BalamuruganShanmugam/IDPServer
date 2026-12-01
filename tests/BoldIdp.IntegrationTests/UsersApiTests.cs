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
