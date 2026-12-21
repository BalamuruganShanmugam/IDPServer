using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewLockApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewLockApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<Review> SeedAsync()
    {
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "l.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(r);
        return r;
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> PostAsync(Guid id, string action, Guid user, string? permissions = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = content };
        request.Headers.Add("X-User-Id", user.ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static JsonElement Data(JsonElement b) => b.TryGetProperty("data", out var d) ? d : b;

    private async Task<string> RowVersionAsync(Guid id)
    {
        var res = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace");
        return res.Headers.ETag!.Tag;
    }

    [Fact]
    public async Task Lock_returns_contract_starts_review_and_workspace_etag_changes()
    {
        var r = await SeedAsync();
        var before = await RowVersionAsync(r.Id);
        var user = Guid.NewGuid();
        var (response, body) = await PostAsync(r.Id, "lock", user);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var d = Data(body);
        Assert.Equal(user, d.GetProperty("lockedBy").GetGuid());
        Assert.Equal("InReview", d.GetProperty("reviewStatus").GetString());
        Assert.Equal(r.Id, d.GetProperty("reviewId").GetGuid());
        Assert.True(d.GetProperty("expiresAt").GetDateTime() > d.GetProperty("acquiredAt").GetDateTime());
        Assert.NotEqual(before, await RowVersionAsync(r.Id));
    }

    private static StringContent Json(object o) => new(JsonSerializer.Serialize(o), System.Text.Encoding.UTF8, "application/json");

    [Fact]
    public async Task Lock_returns_session_and_timings_and_heartbeat_keeps_it_alive()
    {
        var r = await SeedAsync();
        var user = Guid.NewGuid();
        var d = Data((await PostAsync(r.Id, "lock", user)).Body);
        Assert.NotEqual(Guid.Empty, d.GetProperty("sessionId").GetGuid());
        Assert.Equal(90, d.GetProperty("leaseSeconds").GetInt32());
        Assert.Equal(30, d.GetProperty("heartbeatSeconds").GetInt32());
        var session = d.GetProperty("sessionId").GetGuid();
        var gen = d.GetProperty("lockGeneration").GetInt64();

        var (ok, hb) = await PostAsync(r.Id, "lock/heartbeat", user, null, Json(new { sessionId = session, lockGeneration = gen, userActive = true }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(Data(hb).GetProperty("expiresAt").GetDateTime() > DateTime.UtcNow);

        var (stale, body) = await PostAsync(r.Id, "lock/heartbeat", user, null, Json(new { sessionId = Guid.NewGuid(), lockGeneration = gen, userActive = true }));
        Assert.Equal((HttpStatusCode)423, stale.StatusCode);
        Assert.Equal("held-by-other", body.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Second_tab_of_same_user_with_new_session_is_refused_and_unlock_reason_is_validated()
    {
        var r = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user, null, Json(new { newSession = true }));
        var (second, body) = await PostAsync(r.Id, "lock", user, null, Json(new { newSession = true }));
        Assert.Equal((HttpStatusCode)423, second.StatusCode);
        Assert.Equal("held-by-other", body.GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "unlock", user, null, Json(new { reason = "bogus" }))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(r.Id, "unlock", user, null, Json(new { reason = "pageClose" }))).Response.StatusCode);
    }

    [Fact]
    public async Task Tc003_Parallel_lock_requests_give_exactly_one_owner()
    {
        var r = await SeedAsync();
        var users = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToList();
        var results = await Task.WhenAll(users.Select(u => PostAsync(r.Id, "lock", u, "Review.Work,Review.Manage")));
        Assert.Equal(1, results.Count(x => x.Response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, results.Count(x => (int)x.Response.StatusCode == 423));
    }

    [Fact]
    public async Task Admin_unlock_reason_requires_force_unlock_permission()
    {
        var r = await SeedAsync();
        var owner = Guid.NewGuid();
        await PostAsync(r.Id, "lock", owner);
        var (denied, _) = await PostAsync(r.Id, "unlock", Guid.NewGuid(), "Review.Work", Json(new { reason = "admin" }));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var (ok, _) = await PostAsync(r.Id, "unlock", Guid.NewGuid(), "Review.Work,Review.ForceUnlock", Json(new { reason = "admin" }));
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
    }

    [Fact]
    public async Task Lock_held_by_other_is_423_with_locked_by_and_expires_at()
    {
        var r = await SeedAsync();
        var owner = Guid.NewGuid();
        await PostAsync(r.Id, "lock", owner);
        var (response, body) = await PostAsync(r.Id, "lock", Guid.NewGuid(), "Review.Work,Review.Manage");
        Assert.Equal((HttpStatusCode)423, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(owner, body.GetProperty("lockedBy").GetGuid());
        Assert.True(body.TryGetProperty("expiresAt", out _));
    }

    [Fact]
    public async Task Lock_accepts_correlation_body_and_rejects_unknown_properties()
    {
        var r = await SeedAsync();
        var user = Guid.NewGuid();
        var ok = await PostAsync(r.Id, "lock", user, content: JsonContent.Create(new { correlationId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.OK, ok.Response.StatusCode);
        var bad = await PostAsync(r.Id, "lock", user, content: JsonContent.Create(new { nope = 1 }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.Response.StatusCode);
    }

    [Fact]
    public async Task Lock_without_Review_Work_is_403_and_unknown_review_is_404()
    {
        var r = await SeedAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, "lock", Guid.NewGuid(), "Review.Read")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Guid.NewGuid(), "lock", Guid.NewGuid())).Response.StatusCode);
    }

    [Fact]
    public async Task Unlock_is_204_idempotent_and_keeps_status()
    {
        var r = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(r.Id, "unlock", user)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(r.Id, "unlock", user)).Response.StatusCode);
        var stored = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!;
        Assert.Null(stored.Lock);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview, stored.ReviewStatus);
    }

    [Fact]
    public async Task Unlock_by_non_owner_is_403_unless_force_unlock()
    {
        var r = await SeedAsync();
        await PostAsync(r.Id, "lock", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, "unlock", Guid.NewGuid(), "Review.Work")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(r.Id, "unlock", Guid.NewGuid(), "Review.Work,Review.ForceUnlock")).Response.StatusCode);
    }

    [Fact]
    public async Task Lock_on_terminal_review_is_409()
    {
        var r = await SeedAsync();
        var u = Guid.NewGuid();
        r.AcquireLock(u, TimeSpan.FromMinutes(15), DateTime.UtcNow);
        r.Reject(u, "x", "n", DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().UpdateAsync(r);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(r.Id, "lock", u)).Response.StatusCode);
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Lock_for_other_tenant_is_404()
    {
        var r = await SeedAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{r.Id}/lock");
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Tenant-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().SendAsync(request)).StatusCode);
    }
}
