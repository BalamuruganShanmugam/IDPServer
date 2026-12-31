using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Release audit H2, H3 and M1: no throw-away database and no API description in production, and downloads only for the agreed roles.</summary>
public sealed class ProductionSafetyTests
{
    private static WebApplicationFactory<Program> Server(string environment, bool allowInMemory) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("Integrations:SecretEncryptionKey", Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));
            if (allowInMemory)
            {
                b.UseSetting("Database:AllowInMemory", "true");
            }
        });

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void The_server_refuses_to_start_without_a_database(string environment)
    {
        using var factory = Server(environment, allowInMemory: false);

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Database:Provider is not set", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", true)]
    [InlineData("Development", true)]
    public async Task The_api_description_is_not_served_in_production(string environment, bool served)
    {
        using var factory = Server(environment, allowInMemory: true);
        var client = factory.CreateClient();

        Assert.Equal(served, (await client.GetAsync("/swagger/v1/swagger.json")).IsSuccessStatusCode);
        Assert.Equal(served, (await client.GetAsync("/swagger/index.html")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData("TenantAdmin", "", true)]
    [InlineData("ManualReviewOperator", "Review.Read,Review.Work", true)]
    [InlineData("ProcessingSupervisor", "Review.Read,Review.Work,Review.Assign", true)]
    [InlineData("DocumentProcessor", "Documents.Upload,Documents.Classify", false)]
    [InlineData("SchemaDesigner", "Schema.Read,Schema.Manage", false)]
    public async Task Only_administrators_and_reviewers_can_download_but_everyone_can_view(string role, string permissions, bool allowed)
    {
        using var factory = Server("Development", allowInMemory: true);
        var client = factory.CreateClient();
        var file = new ByteArrayContent("%PDF-1.4\n%%EOF\n"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        using var form = new MultipartFormDataContent { { file, "Document", "download-rights.pdf" } };
        using var uploaded = JsonDocument.Parse(await (await client.PostAsync("/api/v1/documents/upload", form)).EnsureSuccessStatusCode().Content.ReadAsStringAsync());
        var id = uploaded.RootElement.GetProperty("documentId").GetString();
        client.DefaultRequestHeaders.Add("X-User-Role", role);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-User-Permissions", permissions);
        }

        var expected = allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
        Assert.Equal(expected, (await client.GetAsync($"/api/v1/documents/{id}/download")).StatusCode);
        Assert.Equal(expected, (await client.GetAsync($"/api/v1/documents/{id}/file?download=true")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/documents/{id}/file")).StatusCode);
    }
}
