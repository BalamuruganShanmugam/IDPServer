using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Queue;

public sealed class ReviewQueueTests
{
    private readonly InMemoryReviewRepository _repo = new();
    private GetReviewQueueQueryHandler Queue => new(_repo);
    private GetReviewStatsQueryHandler Stats => new(_repo);

    private async Task<Review> Add(string name, ReviewReason[] reasons, DateTime? created = null, Guid? tenant = null, int missing = 0)
    {
        var fields = Enumerable.Range(0, missing).Select(i => Field("F" + i, "", 0m, FieldValidationStatus.Missing)).ToArray();
        if (fields.Length == 0)
        {
            fields = new[] { Field("A", "v", 0.9m, FieldValidationStatus.Validated) };
        }

        var r = Review.Create(tenant ?? Tenant, Guid.NewGuid(), Guid.NewGuid(), name, "Invoice", reasons, fields, created ?? Now);
        await _repo.SaveAsync(r);
        return r;
    }

    private Task<ReviewQueueResponse> Run(Func<GetReviewQueueQuery, GetReviewQueueQuery>? tweak = null)
    {
        var q = new GetReviewQueueQuery(Tenant, UserA);
        return Handle(tweak?.Invoke(q) ?? q);
    }

    // Mirrors the MediatR pipeline: the validator runs before the handler.
    private async Task<ReviewQueueResponse> Handle(GetReviewQueueQuery query)
    {
        var result = await new GetReviewQueueQueryValidator().ValidateAsync(query);
        ReviewValidation.ThrowIfInvalid(result);
        return await Queue.Handle(query, default);
    }

    [Fact]
    public async Task Default_is_updatedAt_desc_with_paging_metadata()
    {
        await Add("old", new[] { ReviewReason.LowConfidence }, Now.AddHours(-2));
        await Add("new", new[] { ReviewReason.LowConfidence }, Now);
        var page = await Run(q => q with { PageSize = 1 });
        Assert.Equal("new", page.Items.Single().DocumentName);
        Assert.Equal(2, page.TotalCount);
        Assert.True(page.HasMore);
        Assert.False((await Run(q => q with { PageSize = 1, Page = 2 })).HasMore);
    }

    [Fact]
    public async Task Filters_status_reason_assignee_search_and_range()
    {
        var a = await Add("Invoice A.pdf", new[] { ReviewReason.LowConfidence, ReviewReason.ValidationError });
        var b = await Add("Receipt B.pdf", new[] { ReviewReason.ManualReviewRequired }, Now.AddDays(-3));
        a.AcquireLock(UserA, LockDuration, Now);
        await _repo.UpdateAsync(a);

        Assert.Equal(a.Id, (await Run(q => q with { Status = new[] { "inreview" } })).Items.Single().ReviewId);
        Assert.Equal(b.Id, (await Run(q => q with { Status = new[] { "NeedsReview" } })).Items.Single().ReviewId);
        // additional reasons match too
        Assert.Equal(a.Id, (await Run(q => q with { Reason = new[] { "LowConfidence" } })).Items.Single().ReviewId);
        Assert.Equal(2, (await Run(q => q with { Reason = new[] { "LowConfidence", "ManualReviewRequired" } })).TotalCount);
        Assert.Equal(a.Id, (await Run(q => q with { AssignedTo = "me" })).Items.Single().ReviewId);
        Assert.Equal(a.Id, (await Run(q => q with { AssignedTo = UserA.ToString() })).Items.Single().ReviewId);
        Assert.Equal(b.Id, (await Run(q => q with { Search = "receipt" })).Items.Single().ReviewId);
        Assert.Equal(a.Id, (await Run(q => q with { UpdatedFrom = Now.AddDays(-1).ToString("o") })).Items.Single().ReviewId);
        Assert.Equal(b.Id, (await Run(q => q with { UpdatedTo = Now.AddDays(-1).ToString("o") })).Items.Single().ReviewId);
    }

    [Fact]
    public async Task Priority_orders_by_reason_weight_then_issue_count_then_oldest()
    {
        await Add("lowOld", new[] { ReviewReason.LowConfidence }, Now.AddHours(-5));
        await Add("lowNew", new[] { ReviewReason.LowConfidence }, Now);
        await Add("manual", new[] { ReviewReason.ManualReviewRequired }, Now.AddHours(-9));
        await Add("missing1", new[] { ReviewReason.MissingRequiredField }, Now, missing: 1);
        await Add("missing3", new[] { ReviewReason.MissingRequiredField }, Now, missing: 3);
        await Add("classif3", new[] { ReviewReason.ClassificationUncertain }, Now.AddHours(-1), missing: 3);

        var order = (await Run(q => q with { SortBy = "priority" })).Items.Select(i => i.DocumentName).ToList();
        // tier 0 (classification/missing): more issues first, then older first. Tier 1: same issue count -> older first.
        Assert.Equal(new[] { "classif3", "missing3", "missing1", "manual", "lowOld", "lowNew" }, order);
    }

    [Fact]
    public async Task Sorts_by_documentName_confidence_and_issueCount_in_both_directions()
    {
        await Add("b.pdf", new[] { ReviewReason.LowConfidence });
        await Add("a.pdf", new[] { ReviewReason.LowConfidence }, missing: 2);
        Assert.Equal("a.pdf", (await Run(q => q with { SortBy = "documentName", SortDirection = "asc" })).Items[0].DocumentName);
        Assert.Equal("b.pdf", (await Run(q => q with { SortBy = "documentName", SortDirection = "desc" })).Items[0].DocumentName);
        Assert.Equal("a.pdf", (await Run(q => q with { SortBy = "issueCount" })).Items[0].DocumentName);
        Assert.Equal("a.pdf", (await Run(q => q with { SortBy = "confidence", SortDirection = "asc" })).Items[0].DocumentName);
    }

    [Fact]
    public async Task Other_tenants_are_never_returned()
    {
        await Add("mine", new[] { ReviewReason.LowConfidence });
        await Add("theirs", new[] { ReviewReason.LowConfidence }, tenant: Guid.NewGuid());
        Assert.Equal("mine", (await Run()).Items.Single().DocumentName);
    }

    [Theory]
    [InlineData(0, 10, null, null, null, null, "page")]
    [InlineData(1, 0, null, null, null, null, "pageSize")]
    [InlineData(1, 101, null, null, null, null, "pageSize")]
    [InlineData(1, 10, "bogus", null, null, null, "status")]
    [InlineData(1, 10, "7", null, null, null, "status")]
    [InlineData(1, 10, null, "bogus", null, null, "reason")]
    [InlineData(1, 10, null, null, "bogus", null, "sortBy")]
    [InlineData(1, 10, null, null, null, "sideways", "sortDirection")]
    public async Task Invalid_parameters_are_400_with_field_errors(int page, int size, string? status, string? reason, string? sortBy, string? dir, string field)
    {
        var ex = await Assert.ThrowsAsync<ReviewRequestValidationException>(() => Run(q => q with
        {
            Page = page, PageSize = size, Status = status is null ? null : new[] { status },
            Reason = reason is null ? null : new[] { reason }, SortBy = sortBy, SortDirection = dir
        }));
        Assert.Contains(ex.Errors, e => e.Field == field);
    }

    [Fact]
    public async Task Invalid_assignee_date_search_and_me_without_user_are_400()
    {
        await Assert.ThrowsAsync<ReviewRequestValidationException>(() => Run(q => q with { AssignedTo = "x" }));
        await Assert.ThrowsAsync<ReviewRequestValidationException>(() => Run(q => q with { UpdatedFrom = "nope" }));
        await Assert.ThrowsAsync<ReviewRequestValidationException>(() => Run(q => q with { Search = new string('a', 201) }));
        await Assert.ThrowsAsync<ReviewUnauthorizedException>(() => Handle(new GetReviewQueueQuery(Tenant, null, AssignedTo: "me")));
    }

    [Fact]
    public void Queue_item_exposes_only_approved_fields()
    {
        var names = typeof(ReviewQueueItemDto).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[]
        {
            "AssignedTo", "Confidence", "DocumentName", "DocumentType", "IssueCount", "LockedBy", "ReviewId", "ReviewReason", "ReviewStatus", "SchemaName", "SchemaVersion", "UpdatedAt"
        }, names);
    }

    [Fact]
    public async Task Stats_counts_equal_queue_totals_and_cover_all_keys()
    {
        var a = await Add("a", new[] { ReviewReason.LowConfidence, ReviewReason.ValidationError }, Now.AddHours(-4));
        await Add("b", new[] { ReviewReason.ManualReviewRequired }, Now.AddHours(-8));
        await Add("other", new[] { ReviewReason.LowConfidence }, tenant: Guid.NewGuid());
        a.AcquireLock(UserA, LockDuration, Now);
        a.Reject(UserA, "bad", false, "n", Now.AddSeconds(600));
        await _repo.UpdateAsync(a);

        var stats = await Stats.Handle(new GetReviewStatsQuery(Tenant), default);
        Assert.Equal(4, stats.ByStatus.Count);
        Assert.Equal(5, stats.ByReason.Count);
        foreach (var (status, count) in stats.ByStatus)
        {
            Assert.Equal(count, (await Run(q => q with { Status = new[] { status } })).TotalCount);
        }

        foreach (var (reason, count) in stats.ByReason)
        {
            // Stats count every review; the queue's default is the active set only, so ask for all statuses explicitly.
            Assert.Equal(count, (await Run(q => q with { Reason = new[] { reason }, Status = new[] { "NeedsReview", "InReview", "Approved", "Rejected" } })).TotalCount);
        }

        Assert.Equal(1, stats.ByStatus["Rejected"]);
        Assert.Equal(2, stats.ByReason["LowConfidence"] + stats.ByReason["ManualReviewRequired"]);
        Assert.Equal(600, stats.AverageReviewDurationSeconds);
        Assert.Equal(Now.AddHours(-8), stats.OldestNeedsReviewAt);
    }

    [Fact]
    public async Task Stats_of_an_empty_tenant_are_zero_with_null_aggregates()
    {
        var stats = await Stats.Handle(new GetReviewStatsQuery(Guid.NewGuid()), default);
        Assert.All(stats.ByStatus.Values, v => Assert.Equal(0, v));
        Assert.All(stats.ByReason.Values, v => Assert.Equal(0, v));
        Assert.Null(stats.AverageReviewDurationSeconds);
        Assert.Null(stats.OldestNeedsReviewAt);
    }

    [Fact]
    public async Task Default_order_is_createdAt_desc_then_priority_then_id()
    {
        var t = Now;
        var low = await Add("low", new[] { ReviewReason.LowConfidence }, t);
        var missing = await Add("missing", new[] { ReviewReason.MissingRequiredField }, t, missing: 1);
        await Add("older", new[] { ReviewReason.MissingRequiredField }, t.AddHours(-1), missing: 5);
        var order = (await Run()).Items.Select(i => i.DocumentName).ToList();
        Assert.Equal(new[] { "missing", "low", "older" }, order);
        Assert.NotEqual(low.Id, missing.Id);
    }

    [Fact]
    public async Task Equal_keys_fall_back_to_ascending_review_id()
    {
        var a = await Add("same1", new[] { ReviewReason.LowConfidence }, Now);
        var b = await Add("same2", new[] { ReviewReason.LowConfidence }, Now);
        var ids = (await Run()).Items.Select(i => i.ReviewId).ToList();
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x).ToList(), ids);
    }

    [Fact]
    public async Task Me_filters_to_the_caller_and_other_reviewers_are_excluded()
    {
        var mine = await Add("mine", new[] { ReviewReason.LowConfidence });
        mine.Start(UserA, Now);
        await _repo.UpdateAsync(mine);
        var theirs = await Add("theirs", new[] { ReviewReason.LowConfidence });
        theirs.Start(UserB, Now);
        await _repo.UpdateAsync(theirs);
        var page = await Run(q => q with { AssignedTo = "me" });
        Assert.Equal("mine", page.Items.Single().DocumentName);
        Assert.Empty((await Run(q => q with { AssignedTo = Guid.NewGuid().ToString() })).Items);
    }

    [Fact]
    public async Task Updated_range_end_is_inclusive_and_last_page_has_no_more()
    {
        await Add("edge", new[] { ReviewReason.LowConfidence }, Now);
        var page = await Run(q => q with { UpdatedTo = Now.ToString("O") });
        Assert.Single(page.Items);
        Assert.False(page.HasMore);
        Assert.Empty((await Run(q => q with { UpdatedTo = Now.AddTicks(-1).ToString("O") })).Items);
    }

    [Fact]
    public async Task Expired_locks_are_not_reported_as_lockedBy()
    {
        var r = await Add("locked", new[] { ReviewReason.LowConfidence });
        r.AcquireLock(UserA, TimeSpan.FromMilliseconds(1), DateTime.UtcNow.AddMinutes(-5));
        await _repo.UpdateAsync(r);
        Assert.Null((await Run()).Items.Single().LockedBy);
    }

    [Fact]
    public async Task Stats_never_include_other_tenants()
    {
        await Add("other", new[] { ReviewReason.LowConfidence }, tenant: Guid.NewGuid());
        var stats = await Stats.Handle(new GetReviewStatsQuery(Tenant), default);
        Assert.All(stats.ByStatus.Values, v => Assert.Equal(0, v));
        Assert.Null(stats.OldestNeedsReviewAt);
    }

    [Theory]
    [InlineData(-1, 10, "page")]
    [InlineData(1, 0, "pageSize")]
    public async Task Negative_and_zero_paging_are_rejected(int page, int size, string field)
    {
        var ex = await Assert.ThrowsAsync<ReviewRequestValidationException>(() => Run(q => q with { Page = page, PageSize = size }));
        Assert.Contains(ex.Errors, e => e.Field == field);
    }
}
