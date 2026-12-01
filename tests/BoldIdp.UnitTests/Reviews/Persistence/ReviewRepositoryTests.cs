using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Persistence;

public sealed class ReviewRepositoryTests
{
    private readonly IReviewRepository _repo = new InMemoryReviewRepository();

    [Fact]
    public async Task Save_And_Get_RoundTrips()
    {
        var review = NewReview();
        await _repo.SaveAsync(review);
        Assert.Same(review, await _repo.GetAsync(Tenant, review.Id));
        Assert.True(await _repo.ExistsAsync(Tenant, review.Id));
    }

    [Fact]
    public async Task Save_Duplicate_Throws()
    {
        var review = NewReview();
        await _repo.SaveAsync(review);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveAsync(review));
    }

    [Fact]
    public async Task Missing_Returns_Null_Or_False_Without_Throwing()
    {
        var id = Guid.NewGuid();
        Assert.Null(await _repo.GetAsync(Tenant, id));
        Assert.False(await _repo.ExistsAsync(Tenant, id));
        Assert.False(await _repo.DeleteAsync(Tenant, id));
        Assert.False(await _repo.UpdateAsync(NewReview()));
    }

    [Fact]
    public async Task Update_Replaces_Stored_State()
    {
        var review = NewReview();
        await _repo.SaveAsync(review);
        review.AcquireLock(UserA, LockDuration, Now);
        Assert.True(await _repo.UpdateAsync(review));
        Assert.Equal(ReviewStatus.InReview, (await _repo.GetAsync(Tenant, review.Id))!.ReviewStatus);
    }

    [Fact]
    public async Task Delete_Removes()
    {
        var review = NewReview();
        await _repo.SaveAsync(review);
        Assert.True(await _repo.DeleteAsync(Tenant, review.Id));
        Assert.Null(await _repo.GetAsync(Tenant, review.Id));
    }

    [Fact]
    public async Task Other_Tenant_Sees_Nothing()
    {
        var review = NewReview();
        await _repo.SaveAsync(review);
        var other = Guid.NewGuid();
        Assert.Null(await _repo.GetAsync(other, review.Id));
        Assert.False(await _repo.ExistsAsync(other, review.Id));
        Assert.False(await _repo.DeleteAsync(other, review.Id));
        Assert.Empty(await _repo.ListAsync(other));
        Assert.True(await _repo.ExistsAsync(Tenant, review.Id));
    }

    [Fact]
    public async Task List_Filters_By_Status_And_Orders_Newest_First()
    {
        var a = NewReview();
        var b = InReview();
        await _repo.SaveAsync(a);
        await _repo.SaveAsync(b);
        Assert.Equal(2, (await _repo.ListAsync(Tenant)).Count);
        Assert.Equal(b.Id, Assert.Single(await _repo.ListAsync(Tenant, ReviewStatus.InReview)).Id);
        Assert.Equal(a.Id, Assert.Single(await _repo.ListAsync(Tenant, ReviewStatus.NeedsReview)).Id);
    }

    [Fact]
    public async Task Concurrent_Saves_And_Updates_Are_Safe()
    {
        var reviews = Enumerable.Range(0, 100).Select(_ => NewReview()).ToList();
        await Parallel.ForEachAsync(reviews, async (r, _) => await _repo.SaveAsync(r));
        await Parallel.ForEachAsync(reviews, async (r, _) => Assert.True(await _repo.UpdateAsync(r)));
        Assert.Equal(100, (await _repo.ListAsync(Tenant)).Count);
    }

    [Fact]
    public async Task Concurrent_Duplicate_Save_Has_One_Winner()
    {
        var review = NewReview();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            try { await _repo.SaveAsync(review); return true; } catch (InvalidOperationException) { return false; }
        }));
        Assert.Single(results.Where(x => x));
    }
}
