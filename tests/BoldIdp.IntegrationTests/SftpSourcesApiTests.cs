using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-009F API: AC-SFTP-01, AC-SFTP-02, permissions.</summary>
public sealed class SftpSourcesApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SftpSourcesApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static object Source(string name = "Vendor invoices", string host = "sftp.company.example", int port = 22) => new
    {
        name,
        host,
        port,
        username = "vendor",
        authMethod = "Password",
        password = "s3cret-value",
        sourceFolder = "/incoming",
        afterImport = "Move",
        processedFolder = "/processed",
        failedFolder = "/failed",
        pollIntervalMinutes = 5,
        enabled = false
    };

    private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null, string? permissions = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static JsonElement Data(string json)
    {
        var root = JsonDocument.Parse(json).RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) && d.ValueKind != JsonValueKind.Null ? d : root;
    }

    [Fact]
    public async Task Settings_report_types_and_size()
    {
        var settings = Data(await (await _factory.CreateClient().SendAsync(Request(HttpMethod.Get, "/api/v1/sftp-sources/settings"))).Content.ReadAsStringAsync());
        Assert.True(settings.GetProperty("enabled").GetBoolean());
        Assert.Equal(50, settings.GetProperty("maxFileSizeMb").GetInt32());
    }

    [Fact]
    public async Task Create_never_returns_the_password_and_starts_as_draft()
    {
        var client = _factory.CreateClient();
        var create = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/sftp-sources", Source($"Draft {Guid.NewGuid():N}")));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var json = await create.Content.ReadAsStringAsync();
        Assert.DoesNotContain("s3cret-value", json);
        var created = Data(json);
        Assert.True(created.GetProperty("hasPassword").GetBoolean());
        Assert.Equal("Draft", created.GetProperty("status").GetString());

        var id = created.GetProperty("id").GetString();
        var resumed = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/sftp-sources/{id}/resume"))).Content.ReadAsStringAsync());
        Assert.Equal("Running", resumed.GetProperty("status").GetString());
        var paused = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/sftp-sources/{id}/pause"))).Content.ReadAsStringAsync());
        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Request(HttpMethod.Delete, $"/api/v1/sftp-sources/{id}"))).StatusCode);
    }

    [Fact]
    public async Task Invalid_host_returns_a_field_error()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/sftp-sources", Source(host: "sftp://bad")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("host", body.GetProperty("errors")[0].GetProperty("field").GetString());
    }

    [Fact]
    public async Task Test_against_a_closed_port_fails_on_reachability()
    {
        var result = Data(await (await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/sftp-sources/test", Source(host: "127.0.0.1", port: 1)))).Content.ReadAsStringAsync());
        Assert.False(result.GetProperty("succeeded").GetBoolean());
        Assert.Equal("Host reachable", result.GetProperty("checks")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Read_only_users_cannot_change_sources()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/sftp-sources", Source(), permissions: "Integrations.Read"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
