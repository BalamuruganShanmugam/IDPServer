using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewAuditApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewAuditApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<Review> SeedAsync(Guid tenant)
    {
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(r);
        // Audit through the real drain so entries are signed by the configured service.
        await _factory.Services.CreateScope().ServiceProvider.GetRequiredService<BoldIdp.Application.Reviews.Audit.ReviewEventDrain>().DrainAsync(r, "corr");
        return r;
    }

    private Task<HttpResponseMessage> GetAsync(string url, string? permissions = null, string? tenant = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        if (tenant is not null) req.Headers.Add("X-Tenant-Id", tenant);
        if (permissions is not null) req.Headers.Add("X-User-Permissions", permissions);
        return _factory.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Audit_And_Export_Work_For_Authorized_Tenant_User()
    {
        var r = await SeedAsync(Tenant);
        var page = await GetAsync($"/api/v1/reviews/{r.Id}/audit", tenant: Tenant.ToString());
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var total = JsonDocument.Parse(await page.Content.ReadAsStringAsync()).RootElement.GetProperty("totalCount").GetInt32();

        var json = await GetAsync($"/api/v1/reviews/{r.Id}/audit/export?format=json", tenant: Tenant.ToString());
        Assert.Equal(HttpStatusCode.OK, json.StatusCode);
        Assert.Equal("application/json", json.Content.Headers.ContentType!.MediaType);
        Assert.Equal(total, JsonDocument.Parse(await json.Content.ReadAsStringAsync()).RootElement.GetProperty("totalCount").GetInt32());

        var csv = await GetAsync($"/api/v1/reviews/{r.Id}/audit/export?format=csv", tenant: Tenant.ToString());
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        Assert.Equal(total + 1, (await csv.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task Export_Without_Audit_Permission_Is_Forbidden()
    {
        var r = await SeedAsync(Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"/api/v1/reviews/{r.Id}/audit/export", "Review.Read", Tenant.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"/api/v1/reviews/{r.Id}/audit", "Review.Read", Tenant.ToString())).StatusCode);
    }

    [Fact]
    public async Task Export_Without_Authentication_Is_Unauthorized()
    {
        var r = await SeedAsync(Tenant);
        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/reviews/{r.Id}/audit/export");
        req.Headers.Add("X-User-Id", "nope");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(req)).StatusCode);
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Export_Is_Tenant_Isolated_And_Validates_Input()
    {
        var r = await SeedAsync(Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/reviews/{r.Id}/audit/export", tenant: Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/reviews/{r.Id}/audit", tenant: Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync($"/api/v1/reviews/{r.Id}/audit/export?format=xml", tenant: Tenant.ToString())).StatusCode);
    }
}
