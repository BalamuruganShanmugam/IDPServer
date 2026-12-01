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
