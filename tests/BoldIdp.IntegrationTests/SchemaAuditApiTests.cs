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
