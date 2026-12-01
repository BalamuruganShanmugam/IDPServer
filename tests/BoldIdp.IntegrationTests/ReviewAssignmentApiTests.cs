using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewAssignmentApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid NotReviewer = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
    private readonly WebApplicationFactory<Program> _factory;

    private sealed class Lookup : IReviewerRoleLookup, BoldIdp.Application.Reviews.IPlaceholderReviewDependency
    {
        public string Name => "TestLookup";
        public string Description => "test";
        public Task<bool> IsReviewerAsync(Guid t, Guid u, CancellationToken ct = default) => Task.FromResult(u != NotReviewer);
    }

    public ReviewAssignmentApiTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IReviewerRoleLookup>();
            s.AddSingleton<IReviewerRoleLookup, Lookup>();
        }));

    private async Task<Review> SeedAsync()
    {
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(r);
        return r;
    }

    private async Task<string> RowVersionAsync(Guid id)
    {
        var res = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace");
        return res.Headers.ETag!.Tag.Trim('"');
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> PostAsync(Guid id, string action, object body, string? permissions = null, string? tenant = null, string? user = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user ?? Guid.NewGuid().ToString());
        if (tenant is not null) request.Headers.Add("X-Tenant-Id", tenant);
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static void AssertProblem(HttpResponseMessage r) => Assert.Equal("application/problem+json", r.Content.Headers.ContentType?.MediaType);

    private async Task<Review> SeedAssignedAsync(Guid assignee)
    {
        var r = await SeedAsync();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(r.Id, "assign", new { reviewerId = assignee, rowVersion = await RowVersionAsync(r.Id) })).Response.StatusCode);
        return r;
    }

    // ---------- assign ----------

    [Fact]
    public async Task Assign_200_returns_contract_and_does_not_change_status()
    {
        var r = await SeedAsync();
        var reviewer = Guid.NewGuid();
        var (res, body) = await PostAsync(r.Id, "assign", new { reviewerId = reviewer, notes = "Client request", rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(reviewer, body.GetProperty("assignedTo").GetGuid());
        Assert.Equal("NeedsReview", body.GetProperty("reviewStatus").GetString());
        Assert.True(body.TryGetProperty("assignedAt", out _));
        Assert.True(body.TryGetProperty("assignedToName", out var n) && n.ValueKind == JsonValueKind.Null);
        var history = await _factory.Services.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(Tenant, r.Id);
        Assert.Equal("Client request", history.Single(a => a.EventType == "ReviewAssigned").Metadata["notes"]);
    }

    [Fact]
    public async Task Assign_400_missing_rowVersion_missing_reviewer_and_unknown_property()
    {
        var r = await SeedAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid() })).Response.StatusCode);
        var (res, _) = await PostAsync(r.Id, "assign", new { rowVersion = "AQ==" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        AssertProblem(res);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = "AQ==", nope = 1 })).Response.StatusCode);
    }

    [Fact]
    public async Task Assign_401_when_user_is_not_a_guid()
    {
        var r = await SeedAsync();
        var (res, _) = await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = "AQ==" }, user: "not-a-guid");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Assign_403_without_Review_Assign()
    {
        var r = await SeedAsync();
        var (res, _) = await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = await RowVersionAsync(r.Id) }, "Review.Work,Review.Read");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Assign_404_cross_tenant_and_unknown()
    {
        var r = await SeedAsync();
        var (res, _) = await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = "AQ==" }, tenant: OtherTenant.ToString());
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        AssertProblem(res);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Guid.NewGuid(), "assign", new { reviewerId = Guid.NewGuid(), rowVersion = "AQ==" })).Response.StatusCode);
    }

    [Fact]
    public async Task Assign_409_already_assigned_stale_rowVersion_and_terminal()
    {
        var r = await SeedAssignedAsync(Guid.NewGuid());
        var (already, _) = await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.Conflict, already.StatusCode);
        AssertProblem(already);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(r.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = "AQ==" })).Response.StatusCode);

        var t = await SeedAsync();
        var owner = Guid.NewGuid();
        await PostAsync(t.Id, "lock", new { }, user: owner.ToString());
        await PostAsync(t.Id, "reject", new { reason = "r", notes = "n", requiresReExtraction = false, rowVersion = await RowVersionAsync(t.Id) }, user: owner.ToString());
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(t.Id, "assign", new { reviewerId = Guid.NewGuid(), rowVersion = await RowVersionAsync(t.Id) })).Response.StatusCode);
    }

    [Fact]
    public async Task Assign_422_target_is_not_a_tenant_reviewer()
    {
        var r = await SeedAsync();
        var (res, body) = await PostAsync(r.Id, "assign", new { reviewerId = NotReviewer, rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        AssertProblem(res);
        Assert.Contains("reviewerId", body.ToString());
    }

    // ---------- reassign ----------

    [Fact]
    public async Task Reassign_200_returns_contract()
    {
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        var r = await SeedAssignedAsync(first);
        var (res, body) = await PostAsync(r.Id, "reassign", new { toReviewerId = next, reason = "PreviousReviewerUnavailable", notes = "On leave", rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(first, body.GetProperty("previousReviewer").GetGuid());
        Assert.Equal(next, body.GetProperty("newReviewer").GetGuid());
        Assert.Equal("NeedsReview", body.GetProperty("reviewStatus").GetString());
        Assert.True(body.TryGetProperty("reassignedAt", out _));
        var history = await _factory.Services.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(Tenant, r.Id);
        Assert.Equal("On leave", history.Single(a => a.EventType == "ReviewReassigned").Metadata["notes"]);
    }

    [Fact]
    public async Task Reassign_400_validation()
    {
        var r = await SeedAssignedAsync(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "reassign", new { toReviewerId = Guid.NewGuid(), reason = "x" })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "reassign", new { toReviewerId = Guid.NewGuid(), rowVersion = "AQ==" })).Response.StatusCode);
        var (res, _) = await PostAsync(r.Id, "reassign", new { toReviewerId = Guid.NewGuid(), reason = new string('x', 101), rowVersion = "AQ==" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        AssertProblem(res);
    }

    [Fact]
    public async Task Reassign_401_403()
    {
        var r = await SeedAssignedAsync(Guid.NewGuid());
        var body = new { toReviewerId = Guid.NewGuid(), reason = "x", rowVersion = "AQ==" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(r.Id, "reassign", body, user: "nope")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, "reassign", body, "Review.Work")).Response.StatusCode);
    }

    [Fact]
    public async Task Reassign_409_unassigned_same_reviewer_stale_and_locked_without_manage()
    {
        var u = await SeedAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(u.Id, "reassign", new { toReviewerId = Guid.NewGuid(), reason = "x", rowVersion = await RowVersionAsync(u.Id) })).Response.StatusCode);

        var assignee = Guid.NewGuid();
        var r = await SeedAssignedAsync(assignee);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(r.Id, "reassign", new { toReviewerId = assignee, reason = "x", rowVersion = await RowVersionAsync(r.Id) })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(r.Id, "reassign", new { toReviewerId = Guid.NewGuid(), reason = "x", rowVersion = "AQ==" })).Response.StatusCode);

        // Active lock: Review.Assign alone is not enough (403); Review.Manage force-releases and succeeds.
        await PostAsync(r.Id, "lock", new { }, user: assignee.ToString());
        var to = Guid.NewGuid();
        var (denied, _) = await PostAsync(r.Id, "reassign", new { toReviewerId = to, reason = "x", rowVersion = await RowVersionAsync(r.Id) }, "Review.Assign");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var (ok, _) = await PostAsync(r.Id, "reassign", new { toReviewerId = to, reason = "x", rowVersion = await RowVersionAsync(r.Id) }, "Review.Assign,Review.Manage");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Null((await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!.Lock);
    }

    [Fact]
    public async Task Reassign_422_target_is_not_a_tenant_reviewer()
    {
        var r = await SeedAssignedAsync(Guid.NewGuid());
        var (res, _) = await PostAsync(r.Id, "reassign", new { toReviewerId = NotReviewer, reason = "x", rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        AssertProblem(res);
    }

    // ---------- ownership (R3) ----------

    [Fact]
    public async Task Ownership_non_assignee_gets_403_on_lock_draft_approve_reject_and_manage_bypasses()
    {
        var assignee = Guid.NewGuid();
        var stranger = Guid.NewGuid().ToString();
        var r = await SeedAssignedAsync(assignee);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, "lock", new { }, "Review.Work", user: stranger)).Response.StatusCode);

        await PostAsync(r.Id, "lock", new { }, user: assignee.ToString()); // assignee holds the lock
        var rv = await RowVersionAsync(r.Id);
        foreach (var (action, body) in new (string, object)[] { ("draft", new { rowVersion = rv }), ("approve", new { rowVersion = rv }), ("reject", new { reason = "r", notes = "n", rowVersion = rv }) })
        {
            // 403 (ownership) wins over 423 (lock held by another).
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, action, body, "Review.Work", user: stranger)).Response.StatusCode);
        }

        // Review.Manage bypasses ownership only: the foreign lock still yields 423.
        Assert.Equal((HttpStatusCode)423, (await PostAsync(r.Id, "draft", new { rowVersion = await RowVersionAsync(r.Id) }, "Review.Work,Review.Manage", user: stranger)).Response.StatusCode);
    }
}
