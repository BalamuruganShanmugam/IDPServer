using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Persistence;

public sealed class ReviewAuditRepositoryTests
{
    private readonly IReviewAuditRepository _audit = new InMemoryReviewAuditRepository();

    private static ReviewAudit Entry(Guid reviewId, string type, DateTime at, Guid? user = null, Guid? tenant = null, Dictionary<string, string>? meta = null) =>
        new(Guid.NewGuid(), reviewId, tenant ?? Tenant, type, user ?? UserA, at, meta ?? new Dictionary<string, string>());

    [Fact]
    public async Task Store_And_Retrieve_Preserves_Fields()
    {
        var review = Guid.NewGuid();
        var meta = new Dictionary<string, string> { ["before"] = "A", ["after"] = "B" };
        var stored = await _audit.StoreAuditAsync(Entry(review, "FieldModified", Now, meta: meta));
        var history = await _audit.GetAuditHistoryAsync(Tenant, review);
        var e = Assert.Single(history);
        Assert.Equal(stored.Id, e.Id);
        Assert.Equal("FieldModified", e.EventType);
        Assert.Equal(UserA, e.UserId);
        Assert.Equal(Now, e.OccurredAt);
        Assert.Equal("B", e.Metadata["after"]);
    }

    [Fact]
    public async Task Metadata_Is_Copied_On_Store()
    {
        var meta = new Dictionary<string, string> { ["k"] = "v" };
        var review = Guid.NewGuid();
        await _audit.StoreAuditAsync(Entry(review, "X", Now, meta: meta));
        meta["k"] = "changed";
        Assert.Equal("v", (await _audit.GetAuditHistoryAsync(Tenant, review))[0].Metadata["k"]);
    }

    [Fact]
    public async Task History_Is_Chronological_With_Stable_Order_For_Ties()
    {
        var review = Guid.NewGuid();
        await _audit.StoreAuditAsync(Entry(review, "Third", Now.AddMinutes(2)));
        await _audit.StoreAuditAsync(Entry(review, "First", Now));
        await _audit.StoreAuditAsync(Entry(review, "Second-a", Now.AddMinutes(1)));
        await _audit.StoreAuditAsync(Entry(review, "Second-b", Now.AddMinutes(1)));
        Assert.Equal(new[] { "First", "Second-a", "Second-b", "Third" }, (await _audit.GetAuditHistoryAsync(Tenant, review)).Select(e => e.EventType));
    }

    [Fact]
    public async Task Tenant_And_Review_Isolation()
    {
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        await _audit.StoreAuditAsync(Entry(r1, "A", Now));
        await _audit.StoreAuditAsync(Entry(r2, "B", Now));
        Assert.Single(await _audit.GetAuditHistoryAsync(Tenant, r1));
        Assert.Empty(await _audit.GetAuditHistoryAsync(Guid.NewGuid(), r1));
    }

    [Fact]
    public async Task Query_Filters()
    {
        var r = Guid.NewGuid();
        await _audit.StoreAuditAsync(Entry(r, "ReviewLocked", Now, UserA));
        await _audit.StoreAuditAsync(Entry(r, "ReviewApproved", Now.AddMinutes(5), UserB));
        Assert.Single(await _audit.GetAuditEntriesAsync(Tenant, new ReviewAuditQuery(EventType: "ReviewApproved")));
        Assert.Single(await _audit.GetAuditEntriesAsync(Tenant, new ReviewAuditQuery(UserId: UserA)));
        Assert.Single(await _audit.GetAuditEntriesAsync(Tenant, new ReviewAuditQuery(From: Now.AddMinutes(1))));
        Assert.Single(await _audit.GetAuditEntriesAsync(Tenant, new ReviewAuditQuery(To: Now.AddMinutes(1))));
        Assert.Equal(2, (await _audit.GetAuditEntriesAsync(Tenant, new ReviewAuditQuery(ReviewId: r))).Count);
    }

    [Fact]
    public async Task Contract_Exposes_No_Update_Or_Delete()
    {
        var names = typeof(IReviewAuditRepository).GetMethods().Select(m => m.Name).ToArray();
        Assert.DoesNotContain(names, n => n.Contains("Update") || n.Contains("Delete") || n.Contains("Remove"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Concurrent_Writes_Are_All_Stored_With_Unique_Sequences()
    {
        var review = Guid.NewGuid();
        var stored = await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(() => _audit.StoreAuditAsync(Entry(review, "E" + i, Now.AddSeconds(i))))));
        Assert.Equal(200, (await _audit.GetAuditHistoryAsync(Tenant, review)).Count);
        Assert.Equal(200, stored.Select(s => s.Sequence).Distinct().Count());
    }
}
