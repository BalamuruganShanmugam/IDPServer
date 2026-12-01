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

public sealed class ReviewDecisionApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewDecisionApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<(Review Review, Guid FieldId)> SeedAsync()
    {
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(r);
        return (r, f.Id);
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> PostAsync(Guid id, string action, Guid user, object? body = null, string? permissions = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user.ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<string> RowVersionAsync(Guid id)
    {
        var res = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace");
        return res.Headers.ETag!.Tag.Trim('"');
    }

    [Fact]
    public async Task Draft_approve_flow_returns_contract_shapes()
    {
        var (r, fieldId) = await SeedAsync();
        var user = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(r.Id, "lock", user)).Response.StatusCode);

        var (draft, draftBody) = await PostAsync(r.Id, "draft", user, new { modifiedFields = new[] { new { fieldId, fieldValue = "new" } }, notes = "n", rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        Assert.Equal("InReview", draftBody.GetProperty("reviewStatus").GetString());
        Assert.Equal(1, draftBody.GetProperty("summary").GetProperty("modifiedFields").GetInt32());
        Assert.True(draftBody.TryGetProperty("savedAt", out _));
        Assert.Equal(draftBody.GetProperty("rowVersion").GetString(), await RowVersionAsync(r.Id));

        var (approve, approveBody) = await PostAsync(r.Id, "approve", user, new { rowVersion = await RowVersionAsync(r.Id), notes = "ok" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal("Approved", approveBody.GetProperty("reviewStatus").GetString());
        Assert.Equal(user, approveBody.GetProperty("approvedBy").GetGuid());
        Assert.True(approveBody.TryGetProperty("approvedAt", out _));
        Assert.Equal(0, approveBody.GetProperty("summary").GetProperty("issueCount").GetInt32());

        var stored = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!;
        Assert.Null(stored.Lock);
        Assert.NotNull(stored.ApprovedData);
        var history = await _factory.Services.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(Tenant, r.Id);
        Assert.Contains(history, a => a.EventType == "ReviewApproved");
        Assert.Contains(history, a => a.EventType == "ReviewDraftSaved");
    }

    [Fact]
    public async Task Reject_returns_contract_and_is_terminal()
    {
        var (r, _) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);
        var (res, body) = await PostAsync(r.Id, "reject", user, new { reason = "VendorMismatch", notes = "no match", requiresReExtraction = true, rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Rejected", body.GetProperty("reviewStatus").GetString());
        Assert.True(body.GetProperty("requiresReExtraction").GetBoolean());
        Assert.Equal("VendorMismatch", body.GetProperty("reason").GetString());

        var (again, problem) = await PostAsync(r.Id, "draft", user, new { rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("application/problem+json", again.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Error_matrix_400_403_404_409_422_423()
    {
        var (r, _) = await SeedAsync();
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();

        // 423: write without owning a lock
        Assert.Equal((HttpStatusCode)423, (await PostAsync(r.Id, "draft", owner, new { rowVersion = await RowVersionAsync(r.Id) })).Response.StatusCode);

        await PostAsync(r.Id, "lock", owner);
        // 403: assignment ownership (non-assignee without Manage)
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, "draft", other, new { rowVersion = await RowVersionAsync(r.Id) }, "Review.Work")).Response.StatusCode);
        // 423 with Manage: lock held by another
        var (locked, lockedBody) = await PostAsync(r.Id, "draft", other, new { rowVersion = await RowVersionAsync(r.Id) }, "Review.Work,Review.Manage");
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
        Assert.Equal(owner, lockedBody.GetProperty("lockedBy").GetGuid());

        // 400: missing rowVersion, unknown property
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "draft", owner, new { notes = "x" })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "draft", owner, new { nope = 1, rowVersion = "AQ==" })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(r.Id, "reject", owner, new { notes = "x", rowVersion = await RowVersionAsync(r.Id) })).Response.StatusCode);
        // 409: stale rowVersion
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(r.Id, "draft", owner, new { rowVersion = "AQ==" })).Response.StatusCode);
        // 422: unknown fieldId
        Assert.Equal((HttpStatusCode)422, (await PostAsync(r.Id, "draft", owner, new { modifiedFields = new[] { new { fieldId = Guid.NewGuid(), fieldValue = "x" } }, rowVersion = await RowVersionAsync(r.Id) })).Response.StatusCode);
        // 404
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Guid.NewGuid(), "draft", owner, new { rowVersion = "AQ==" })).Response.StatusCode);
    }

    [Fact]
    public async Task Approve_from_needs_review_is_409()
    {
        var (r, _) = await SeedAsync();
        var (res, _) = await PostAsync(r.Id, "approve", Guid.NewGuid(), new { rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task Endpoints_require_Review_Work_and_a_guid_user()
    {
        var (r, _) = await SeedAsync();
        var rv = await RowVersionAsync(r.Id);
        foreach (var (action, body) in new (string, object)[] { ("draft", new { rowVersion = rv }), ("approve", new { rowVersion = rv }), ("reject", new { reason = "r", notes = "n", rowVersion = rv }) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(r.Id, action, Guid.NewGuid(), body, "Review.Read")).Response.StatusCode);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{r.Id}/draft") { Content = JsonContent.Create(new { rowVersion = rv }) };
        request.Headers.Add("X-User-Id", "not-a-guid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(request)).StatusCode);
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Other_tenant_cannot_draft_or_approve()
    {
        var (r, _) = await SeedAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{r.Id}/approve") { Content = JsonContent.Create(new { rowVersion = "AQ==" }) };
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Tenant-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Reject_with_re_extraction_is_consumed_by_the_hosted_service_and_queues_a_job()
    {
        var (r, _) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);
        var rowVersion = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!.RowVersion;
        var reject = await PostAsync(r.Id, "reject", user, new { reason = "Bad", notes = "n", requiresReExtraction = true, rowVersion = Convert.ToBase64String(rowVersion) });
        Assert.Equal(HttpStatusCode.OK, reject.Response.StatusCode);

        // The real BackgroundDocumentProcessor competes for the queue item, so assert on the persisted job instead.
        var jobs = _factory.Services.GetRequiredService<IProcessingJobRepository>();
        for (var i = 0; i < 100; i++)
        {
            if ((await jobs.GetAllAsync()).Any(j => j.DocumentId == r.DocumentId)) break;
            await Task.Delay(50);
        }

        var job = (await jobs.GetAllAsync()).SingleOrDefault(j => j.DocumentId == r.DocumentId);
        Assert.NotNull(job);
    }

    [Fact]
    public async Task DraftResponseContainsETag_DraftResponseETagMatchesRowVersion_DraftMutationChangesETag()
    {
        var (r, fieldId) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);

        var (first, firstBody) = await PostAsync(r.Id, "draft", user, new { modifiedFields = new[] { new { fieldId, fieldValue = "one" } }, notes = "n", rowVersion = await RowVersionAsync(r.Id) });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotNull(first.Headers.ETag); // DraftResponseContainsETag
        var etag1 = first.Headers.ETag!.Tag.Trim('"');
        Assert.Equal(firstBody.GetProperty("rowVersion").GetString(), etag1); // matches body rowVersion
        Assert.Equal(await RowVersionAsync(r.Id), etag1); // matches the current review rowVersion

        var (second, secondBody) = await PostAsync(r.Id, "draft", user, new { modifiedFields = new[] { new { fieldId, fieldValue = "two" } }, notes = "n", rowVersion = etag1 });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var etag2 = second.Headers.ETag!.Tag.Trim('"');
        Assert.NotEqual(etag1, etag2); // DraftMutationChangesETag
        Assert.Equal(secondBody.GetProperty("rowVersion").GetString(), etag2);
    }
}
