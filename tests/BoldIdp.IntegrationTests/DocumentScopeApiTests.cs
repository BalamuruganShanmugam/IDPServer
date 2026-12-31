using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.SchemaPackages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>SG-06, SG-29, SG-32: a user limited to some schemas gets 404 for every document of another schema, on every route that takes an ID.</summary>
public sealed class DocumentScopeApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly string[] Reads =
    [
        "", "/status", "/classification", "/ocr", "/extraction", "/content", "/file", "/download", "/details", "/summary", "/fields", "/history",
        "/export/json", "/export/xml", "/export/csv", "/export/xlsx", "/viewer-metadata", "/workspace", "/review-workspace",
    ];

    private readonly WebApplicationFactory<Program> _factory;

    public DocumentScopeApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Another_Schemas_Document_Is_Not_Found_And_Stays_And_The_Own_One_Works()
    {
        using var client = _factory.CreateClient();
        var admin = await IdentityTestClient.LoginTokenAsync(client);
        var id = await UploadAsync(client, admin);
        var packages = await _factory.Services.CreateScope().ServiceProvider.GetRequiredService<ISchemaPackageRepository>().ListAsync(true);
        var own = packages.Single(r => r.Package.SchemaName == "Invoice Processing").Package.PackageId.Value;
        var other = packages.First(r => r.Package.SchemaName != "Invoice Processing").Package.PackageId.Value;
        var job = (await _factory.Services.CreateScope().ServiceProvider.GetRequiredService<IProcessingJobRepository>().GetAllAsync()).First(j => j.DocumentId == id).JobId;
        var insider = await UserAsync(client, admin, own);
        var unlimited = await UserAsync(client, admin, null);
        var outsider = await UserAsync(client, admin, other);

        var wrong = new List<string>();
        foreach (var route in Reads.Select(r => $"/api/v1/documents/{id}{r}").Append($"/api/v1/processing/jobs/{job}/progress"))
        {
            // The review page and the download are closed to this role in any schema; the limit must not change that. The download is refused
            // before the document is looked up, so the answer is the same for every ID.
            var download = route.EndsWith("/download", StringComparison.Ordinal);
            var closed = download || route.EndsWith("/review-workspace", StringComparison.Ordinal);
            if (await StatusAsync(outsider, HttpMethod.Get, route) is var no && no != (download ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound)) wrong.Add($"outsider GET {route}: {no}");
            var expected = await StatusAsync(unlimited, HttpMethod.Get, route);
            if (expected != (closed ? HttpStatusCode.Forbidden : HttpStatusCode.OK)) wrong.Add($"unlimited GET {route}: {expected}");
            if (await StatusAsync(insider, HttpMethod.Get, route) is var yes && yes != expected) wrong.Add($"insider GET {route}: {yes}");
        }

        foreach (var (method, route, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, $"/api/v1/documents/{id}/classification/override", new { documentType = "Receipt", reason = "Checked" }),
            (HttpMethod.Post, $"/api/v1/documents/{id}/reprocess", null),
            (HttpMethod.Delete, $"/api/v1/documents/{id}", null),
        })
        {
            if (await StatusAsync(outsider, method, route, body) is var no && no != HttpStatusCode.NotFound) wrong.Add($"outsider {method} {route}: {no}");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));

        // SG-32: the dashboards show and count the documents of the caller's schemas only.
        foreach (var (token, sees) in new[] { (outsider, false), (insider, true), (unlimited, true) })
        {
            var dashboard = (await JsonAsync(token, HttpMethod.Get, "/api/v1/dashboard")).GetProperty("data");
            Assert.Equal(sees, dashboard.GetProperty("recentDocuments").EnumerateArray().Any(d => d.GetProperty("documentId").GetGuid() == id));
            var visible = (await JsonAsync(token, HttpMethod.Get, "/api/v1/documents/repository")).GetProperty("data").GetProperty("totalCount").GetInt32();
            Assert.Equal(visible, dashboard.GetProperty("totalDocuments").GetInt32());
            var summary = (await JsonAsync(token, HttpMethod.Get, "/api/v1/documents/dashboard-summary")).GetProperty("data");
            Assert.Equal(visible, summary.GetProperty("total").GetInt32());
        }

        // SG-29: checking values on a review of another schema.
        var review = (await _factory.Services.CreateScope().ServiceProvider.GetRequiredService<IReviewRepository>().ListAsync(BoldIdp.Application.DefaultTenant.Id, null)).First(r => r.DocumentId == id).Id;
        var check = new { modifiedFields = Array.Empty<object>() };
        var (otherReviewer, ownReviewer) = (await UserAsync(client, admin, other, "ManualReviewOperator"), await UserAsync(client, admin, own, "ManualReviewOperator"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(otherReviewer, HttpMethod.Post, $"/api/v1/reviews/{review}/validate", check));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(ownReviewer, HttpMethod.Post, $"/api/v1/reviews/{review}/validate", check));

        // Reviewers may download, but only documents of their schemas.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(otherReviewer, HttpMethod.Get, $"/api/v1/documents/{id}/download"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(ownReviewer, HttpMethod.Get, $"/api/v1/documents/{id}/download"));

        var group = await JsonAsync(outsider, HttpMethod.Post, "/api/v1/documents/delete", new { documentIds = new[] { id } });
        Assert.Equal("Document not found.", Assert.Single(group.GetProperty("skipped").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(0, (await JsonAsync(outsider, HttpMethod.Get, "/api/v1/documents/reprocess/candidates?scope=notApproved")).GetProperty("count").GetInt32());
        Assert.True((await JsonAsync(insider, HttpMethod.Get, "/api/v1/documents/reprocess/candidates?scope=notApproved")).GetProperty("count").GetInt32() > 0);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(insider, HttpMethod.Delete, $"/api/v1/documents/{id}"));

        async Task<HttpStatusCode> StatusAsync(string token, HttpMethod method, string url, object? body = null)
        {
            using var answer = await client.SendAsync(IdentityTestClient.Authed(method, url, token, body));
            return answer.StatusCode;
        }

        async Task<JsonElement> JsonAsync(string token, HttpMethod method, string url, object? body = null) =>
            await IdentityTestClient.JsonAsync(await client.SendAsync(IdentityTestClient.Authed(method, url, token, body)));
    }

    /// <summary>A user with one role, for one schema or for all of them.</summary>
    private async Task<string> UserAsync(HttpClient client, string admin, string? packageId, string role = "DocumentProcessor")
    {
        var email = IdentityTestClient.UniqueEmail("limited");
        var created = await client.SendAsync(IdentityTestClient.Authed(HttpMethod.Post, "/api/v1/admin/users", admin,
            new { name = "Limited", email, roles = new[] { new { role, allSchemas = packageId is null, schemaIds = packageId is null ? [] : new[] { packageId } } } }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        const string password = IdentityTestClient.NewUserPassword;
        var accepted = await client.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token = IdentityTestClient.LatestInvitationToken(_factory, email), password, confirmPassword = password });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        return await IdentityTestClient.LoginTokenAsync(client, email, password);
    }

    private static async Task<Guid> UploadAsync(HttpClient client, string token)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(SamplePdf.WithText("INVOICE\nInvoice Number: INV-2041\nVendor Name: Contoso Ltd"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "Document", "invoice.pdf");
        using var request = IdentityTestClient.Authed(HttpMethod.Post, "/api/v1/documents/upload", token);
        request.Content = form;
        var id = (await IdentityTestClient.JsonAsync(await client.SendAsync(request))).GetProperty("documentId").GetGuid();
        for (var i = 0; i < 300; i++)
        {
            var status = await IdentityTestClient.JsonAsync(await client.SendAsync(IdentityTestClient.Authed(HttpMethod.Get, $"/api/v1/documents/{id}/status", token)));
            if (status.GetProperty("status").GetString() == "ReviewRequired") return id;
            await Task.Delay(100);
        }

        throw new TimeoutException("The document was not read in 30 seconds.");
    }
}
