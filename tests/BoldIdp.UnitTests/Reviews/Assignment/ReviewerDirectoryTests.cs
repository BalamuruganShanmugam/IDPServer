using BoldIdp.Application.Reviews.Assignment;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Assignment;

/// <summary>The people a review can be assigned to, and the names shown next to an assignee or lock owner.</summary>
public sealed class ReviewerDirectoryTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryTenantUserRepository _users = new();
    private readonly InMemoryReviewRepository _reviews = new();

    private async Task<TenantUser> AddUserAsync(string name, UserRole role, bool disabled = false, bool deleted = false, Guid? tenant = null)
    {
        var user = TenantUser.CreateActive(tenant ?? Tenant, name, $"{name.Replace(" ", ".").ToLowerInvariant()}@example.com",
            new[] { new RoleAssignment(role, true, Array.Empty<string>()) }, "hash", At);
        if (disabled) user.Disable(At);
        if (deleted) user.MarkDeleted(At);
        await _users.SaveAsync(user);
        return user;
    }

    private async Task<Review> AssignedReviewAsync(Guid to)
    {
        var review = NewReview();
        review.Assign(to, UserA, Now);
        await _reviews.SaveAsync(review);
        return review;
    }

    [Fact]
    public async Task Lists_Only_Active_Users_With_A_Review_Role_Sorted_By_Name()
    {
        await AddUserAsync("Zoe Operator", UserRole.ManualReviewOperator);
        await AddUserAsync("Lena Supervisor", UserRole.ProcessingSupervisor);
        await AddUserAsync("Asha Admin", UserRole.TenantAdmin);
        await AddUserAsync("Sam Designer", UserRole.SchemaDesigner);
        await AddUserAsync("Dora Processor", UserRole.DocumentProcessor);
        await AddUserAsync("Dan Disabled", UserRole.ManualReviewOperator, disabled: true);
        await AddUserAsync("Del Deleted", UserRole.ManualReviewOperator, deleted: true);
        await AddUserAsync("Otto Other Tenant", UserRole.ManualReviewOperator, tenant: Guid.NewGuid());

        var list = await new GetAssignableReviewersQueryHandler(_users, _reviews).Handle(new GetAssignableReviewersQuery(Tenant), default);

        Assert.Equal(new[] { "Asha Admin", "Lena Supervisor", "Zoe Operator" }, list.Select(r => r.Name));
        Assert.Equal(new[] { "Processing Supervisor" }, list.Single(r => r.Name == "Lena Supervisor").Roles);
    }

    [Fact]
    public async Task Counts_Only_Open_Reviews_Assigned_To_Each_Reviewer()
    {
        var zoe = await AddUserAsync("Zoe Operator", UserRole.ManualReviewOperator);
        var lena = await AddUserAsync("Lena Supervisor", UserRole.ProcessingSupervisor);
        await AssignedReviewAsync(zoe.Id);
        await AssignedReviewAsync(zoe.Id);
        var finished = await AssignedReviewAsync(zoe.Id);
        finished.AcquireLock(zoe.Id, LockDuration, Now);
        finished.Reject(zoe.Id, "Other", false, "not ours", Now);
        await _reviews.UpdateAsync(finished);
        await _reviews.SaveAsync(NewReview()); // unassigned: counts for nobody

        var list = await new GetAssignableReviewersQueryHandler(_users, _reviews).Handle(new GetAssignableReviewersQuery(Tenant), default);

        Assert.Equal(2, list.Single(r => r.UserId == zoe.Id).OpenReviews);
        Assert.Equal(0, list.Single(r => r.UserId == lena.Id).OpenReviews);
    }

    [Fact]
    public async Task Queue_Items_Carry_Assignee_And_Lock_Owner_Names()
    {
        var zoe = await AddUserAsync("Zoe Operator", UserRole.ManualReviewOperator);
        var lena = await AddUserAsync("Lena Supervisor", UserRole.ProcessingSupervisor);
        var review = await AssignedReviewAsync(zoe.Id);
        review.AcquireLock(lena.Id, LockDuration, DateTime.UtcNow, canManage: true);
        await _reviews.UpdateAsync(review);
        await _reviews.SaveAsync(NewReview());

        var page = await new GetReviewQueueQueryHandler(_reviews, users: _users).Handle(new GetReviewQueueQuery(Tenant, UserA, PageSize: 50), default);

        var assigned = page.Items.Single(i => i.ReviewId == review.Id);
        Assert.Equal("Zoe Operator", assigned.AssignedToName);
        Assert.Equal("Lena Supervisor", assigned.LockedByName);
        var free = page.Items.Single(i => i.ReviewId != review.Id);
        Assert.Null(free.AssignedToName);
        Assert.Null(free.LockedByName);
    }

    [Fact]
    public async Task Queue_Without_A_User_Store_Still_Works_Without_Names()
    {
        var review = await AssignedReviewAsync(UserB);

        var page = await new GetReviewQueueQueryHandler(_reviews).Handle(new GetReviewQueueQuery(Tenant, UserA, PageSize: 50), default);

        var item = page.Items.Single(i => i.ReviewId == review.Id);
        Assert.Equal(UserB, item.AssignedTo);
        Assert.Null(item.AssignedToName);
    }
}
