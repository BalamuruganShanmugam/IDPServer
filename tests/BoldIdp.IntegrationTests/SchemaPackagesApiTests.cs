using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class SchemaPackagesApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SchemaPackagesApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<HttpResponseMessage> GetAsync(string url, string? permissions = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (permissions is not null) req.Headers.Add("X-User-Permissions", permissions);
        return await _factory.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Catalog_Returns_Real_Counts_And_Server_Governance()
    {
        var res = await GetAsync("/api/v1/schema-packages");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var root = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        var items = root.GetProperty("items");
        Assert.True(items.GetArrayLength() > 0);
        Assert.Equal(items.GetArrayLength(), root.GetProperty("totalCount").GetInt32());
        foreach (var item in items.EnumerateArray())
        {
            Assert.True(item.GetProperty("fieldCount").GetInt32() > 0);
            Assert.Equal("System", item.GetProperty("source").GetString());
            Assert.True(item.GetProperty("canEdit").GetBoolean());
            var actions = item.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).ToList();
            Assert.Contains("Edit", actions);
            Assert.DoesNotContain("View", actions);
            Assert.Contains("Duplicate", actions);
            Assert.DoesNotContain("Delete", actions); // system packages can be edited but never deleted
        }
    }

    [Fact]
    public async Task Catalog_Without_Manage_Permission_Offers_Only_View_And_Export()
    {
        var res = await GetAsync("/api/v1/schema-packages", "Schema.Read");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var item = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("items")[0];
        var actions = item.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal(new[] { "View", "Export" }, actions);
        Assert.False(item.GetProperty("canEdit").GetBoolean());
    }

    [Fact]
    public async Task Catalog_Without_Read_Permission_Is_Forbidden()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/schema-packages", "Review.Read")).StatusCode);
    }

    [Fact]
    public async Task Details_Match_Catalog_And_Unknown_Id_Is_404()
    {
        var list = JsonDocument.Parse(await (await GetAsync("/api/v1/schema-packages")).Content.ReadAsStringAsync()).RootElement.GetProperty("items");
        var summary = list[0];
        var id = summary.GetProperty("id").GetString()!;

        var res = await GetAsync($"/api/v1/schema-packages/{id}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var detail = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(id, detail.GetProperty("summary").GetProperty("id").GetString());
        Assert.Equal(summary.GetProperty("fieldCount").GetInt32(), detail.GetProperty("schema").GetProperty("fields").GetArrayLength());
        Assert.True(detail.TryGetProperty("createdDate", out _));
        Assert.True(detail.TryGetProperty("modifiedDate", out _));

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("/api/v1/schema-packages/does-not-exist")).StatusCode);
    }
}
