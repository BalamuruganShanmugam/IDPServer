using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewQueueApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewQueueApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<Guid> SeedAsync(string name)
    {
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, PageNumber = 1, Source = "S", ValidationStatus = "NeedsReview" };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), name, "Invoice", "Invoice Processing", "1.0", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        return review.Id;
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> GetAsync(string url, string? permissions = null, string? userId = null, string? tenantId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (userId is not null)
        {
            request.Headers.Add("X-User-Id", userId);
        }

        if (tenantId is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenantId);
        }

        if (permissions is not null)
        {
            request.Headers.Add("X-User-Permissions", permissions);
        }

        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    [Fact]
    public async Task Queue_returns_seeded_review_with_only_approved_fields()
    {
        var id = await SeedAsync("ApiQueue-" + Guid.NewGuid() + ".pdf");
        var (response, body) = await GetAsync("/api/v1/reviews?pageSize=100&search=ApiQueue-&status=NeedsReview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.TryGetProperty("data", out var d) ? d : body;
        var item = data.GetProperty("items").EnumerateArray().First(i => i.GetProperty("reviewId").GetGuid() == id);
        var names = item.EnumerateObject().Select(p => p.Name).ToList();
        Assert.All(names, n => Assert.Contains(n, new[] { "reviewId", "documentName", "documentType", "schemaName", "schemaVersion", "reviewReason", "issueCount", "confidence", "reviewStatus", "updatedAt", "assignedTo", "assignedToName", "lockedBy", "lockedByName", "documentId" }));
        Assert.Equal("Invoice", item.GetProperty("documentType").GetString());
        Assert.Equal("Invoice Processing", item.GetProperty("schemaName").GetString());
        Assert.Equal("1.0", item.GetProperty("schemaVersion").GetString());
        Assert.Equal("NeedsReview", item.GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task Stats_endpoint_returns_counts()
    {
        await SeedAsync("ApiStats.pdf");
        var (response, body) = await GetAsync("/api/v1/reviews/stats");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.TryGetProperty("data", out var d) ? d : body;
        Assert.True(data.GetProperty("byStatus").GetProperty("NeedsReview").GetInt32() >= 1);
        Assert.True(data.GetProperty("byReason").TryGetProperty("LowConfidence", out _));
    }

    [Theory]
    [InlineData("/api/v1/reviews")]
    [InlineData("/api/v1/reviews/stats")]
    public async Task Without_Review_Read_the_response_is_403_problem_json(string url)
    {
        var (response, body) = await GetAsync(url, "Review.Work");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(403, body.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("pageSize=101")]
    [InlineData("page=0")]
    [InlineData("status=Nope")]
    [InlineData("sortBy=bogus")]
    [InlineData("page=abc")]
    [InlineData("pageSize=abc")]
    [InlineData("page=-1")]
    [InlineData("pageSize=0")]
    public async Task Invalid_parameters_are_400_problem_json(string query)
    {
        var (response, body) = await GetAsync("/api/v1/reviews?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(body.GetProperty("errors").GetArrayLength() >= 1);
    }

    [Fact]
    public async Task AssignedTo_me_works_with_the_default_placeholder_identity()
    {
        var (response, _) = await GetAsync("/api/v1/reviews?assignedTo=me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AssignedTo_me_returns_only_the_callers_reviews()
    {
        var user = Guid.NewGuid();
        var id = await SeedAsync("Mine-" + Guid.NewGuid() + ".pdf");
        var repo = _factory.Services.GetRequiredService<IReviewRepository>();
        var review = (await repo.GetAsync(Tenant, id))!;
        review.Assign(user, Guid.NewGuid(), DateTime.UtcNow, null);
        await repo.UpdateAsync(review);
        var (response, body) = await GetAsync("/api/v1/reviews?assignedTo=me", userId: user.ToString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.TryGetProperty("data", out var d) ? d : body;
        Assert.Equal(id, data.GetProperty("items").EnumerateArray().Single().GetProperty("reviewId").GetGuid());
    }

    [Fact]
    public async Task AssignedTo_me_with_a_non_guid_user_is_401_problem_json()
    {
        var (response, body) = await GetAsync("/api/v1/reviews?assignedTo=me", userId: "not-a-guid");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(401, body.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task AssignedTo_me_for_a_user_without_reviews_is_empty()
    {
        var (response, body) = await GetAsync("/api/v1/reviews?assignedTo=me", userId: Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.TryGetProperty("data", out var d) ? d : body;
        Assert.Equal(0, data.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Invalid_page_binding_returns_the_shared_validation_contract()
    {
        var (response, body) = await GetAsync("/api/v1/reviews?page=abc");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith("/validation-error", body.GetProperty("type").GetString());
        Assert.True(body.GetProperty("errors").GetArrayLength() > 0);
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Stats_do_not_include_other_tenants()
    {
        var other = Guid.NewGuid();
        var (response, body) = await GetAsync("/api/v1/reviews/stats", tenantId: other.ToString());
        var data = body.TryGetProperty("data", out var d) ? d : body;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, data.GetProperty("byStatus").GetProperty("NeedsReview").GetInt32());
    }

    [Fact]
    public async Task Paging_walks_all_pages_without_overlap()
    {
        var tenant = Tenant;
        var repo = _factory.Services.GetRequiredService<IReviewRepository>();
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, PageNumber = 1, Source = "S", ValidationStatus = "NeedsReview" };
        var saved = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var review = Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), $"p{i}.pdf", "Invoice", "Invoice Processing", "1.0", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow.AddMinutes(i));
            await repo.SaveAsync(review);
            saved.Add(review.Id);
        }

        // The default tenant is shared with other tests, so walk until the last page rather than assuming a page count.
        var seen = new List<Guid>();
        for (var page = 1; page <= 200; page++)
        {
            var (_, body) = await GetAsync($"/api/v1/reviews?page={page}&pageSize=2", tenantId: tenant.ToString());
            var data = body.TryGetProperty("data", out var d) ? d : body;
            seen.AddRange(data.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("reviewId").GetGuid()));
            if (!data.GetProperty("hasMore").GetBoolean())
            {
                break;
            }
        }

        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.All(saved, id => Assert.Contains(id, seen));
    }
}
