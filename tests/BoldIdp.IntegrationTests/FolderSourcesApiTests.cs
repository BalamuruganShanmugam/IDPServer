using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-009D API: AC-01, AC-02, AC-11.</summary>
public sealed class FolderSourcesApiTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "boldidp-folder-api", Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> _factory;

    public FolderSourcesApiTests(WebApplicationFactory<Program> factory)
    {
        Directory.CreateDirectory(Path.Combine(_root, "Invoices"));
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["FolderIntake:AllowedRoots:0"] = _root })));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private object Folder(string name = "Scanner inbox", string? path = null) => new
    {
        name,
        path = path ?? Path.Combine(_root, "Invoices"),
        includeSubfolders = false,
        fileTypes = new[] { "PDF", "JPG" },
        settleSeconds = 30,
        afterImport = "Move",
        processedFolder = "Processed",
        failedFolder = "Failed",
        maxRetries = 3,
        pollIntervalMinutes = 5,
        enabled = true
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
    public async Task Settings_report_the_allowed_roots_and_types()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Get, "/api/v1/folder-sources/settings"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = Data(await response.Content.ReadAsStringAsync());
        Assert.True(settings.GetProperty("enabled").GetBoolean());
        Assert.Equal(new[] { "PDF", "JPG", "PNG" }, settings.GetProperty("fileTypes").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task Create_Get_Pause_Resume_CheckAgain_And_Delete()
    {
        var client = _factory.CreateClient();
        var create = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/folder-sources", Folder()));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = Data(await create.Content.ReadAsStringAsync());
        var id = created.GetProperty("id").GetString();
        Assert.Equal("Active", created.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Get, $"/api/v1/folder-sources/{id}"))).StatusCode);

        var paused = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/folder-sources/{id}/pause"))).Content.ReadAsStringAsync());
        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        var resumed = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/folder-sources/{id}/resume"))).Content.ReadAsStringAsync());
        Assert.Equal("Active", resumed.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/folder-sources/{id}/check-again"))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Request(HttpMethod.Delete, $"/api/v1/folder-sources/{id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Request(HttpMethod.Get, $"/api/v1/folder-sources/{id}"))).StatusCode);
    }

    [Fact]
    public async Task Folder_outside_the_allowed_roots_returns_field_error()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/folder-sources", Folder(path: Path.GetTempPath())));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("path", body.GetProperty("errors")[0].GetProperty("field").GetString());
    }

    [Fact]
    public async Task Test_and_browse_work_inside_the_roots()
    {
        var client = _factory.CreateClient();
        var test = Data(await (await client.SendAsync(Request(HttpMethod.Post, "/api/v1/folder-sources/test", Folder()))).Content.ReadAsStringAsync());
        Assert.True(test.GetProperty("succeeded").GetBoolean());

        var browse = await client.SendAsync(Request(HttpMethod.Get, $"/api/v1/folder-sources/browse?path={Uri.EscapeDataString(_root)}"));
        Assert.Equal(HttpStatusCode.OK, browse.StatusCode);
        Assert.Contains("Invoices", await browse.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Get, "/api/v1/source-activity"))).StatusCode);
    }

    [Fact]
    public async Task Read_only_users_cannot_change_folders()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/folder-sources", Folder(), permissions: "Integrations.Read"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
