using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>Review history shows who a review was assigned to, by whom, and the comment and reason given.</summary>
public sealed class ReviewAuditAssignmentHistoryTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
    private readonly InMemoryTenantUserRepository _users = new();

    private async Task<TenantUser> AddUserAsync(string name)
    {
        var user = TenantUser.CreateActive(Tenant, name, $"{name.ToLowerInvariant()}@example.com",
            new[] { new RoleAssignment(UserRole.ManualReviewOperator, true, Array.Empty<string>()) }, "hash", At);
        await _users.SaveAsync(user);
        return user;
    }

    private static ReviewAudit Entry(string eventType, Dictionary<string, string> metadata) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Tenant, eventType, UserA, Now, metadata);

    [Fact]
    public async Task Assigned_Entry_Shows_Assignee_Name_And_Comment()
    {
        var maya = await AddUserAsync("Maya");
        var dto = GetReviewAuditQueryHandler.ToDto(Entry(nameof(ReviewAssigned),
            new() { ["assignedTo"] = maya.Id.ToString(), ["notes"] = "Check the expiry date" }));

        var named = (await GetReviewAuditQueryHandler.WithPeopleNamesAsync(new[] { dto }, Tenant, _users, default)).Single();

        Assert.Equal(maya.Id.ToString(), named.Changes["assignedTo"].After);
        Assert.Equal("Maya", named.Changes["assignedToName"].After);
        Assert.Equal("Check the expiry date", named.Changes["notes"].After);
    }

    [Fact]
    public async Task Reassigned_Entry_Shows_Both_Names_Reason_And_Comment()
    {
        var maya = await AddUserAsync("Maya");
        var ravi = await AddUserAsync("Ravi");
        var dto = GetReviewAuditQueryHandler.ToDto(Entry(nameof(ReviewReassigned), new()
        {
            ["previousReviewer"] = maya.Id.ToString(),
            ["newReviewer"] = ravi.Id.ToString(),
            ["reason"] = "Maya is on leave",
            ["notes"] = "Urgent",
        }));

        var named = (await GetReviewAuditQueryHandler.WithPeopleNamesAsync(new[] { dto }, Tenant, _users, default)).Single();

        Assert.Equal(new ReviewAuditChangeDto("Maya", "Ravi"), named.Changes["assignedToName"]);
        Assert.Equal("Maya is on leave", named.Changes["reason"].After);
        Assert.Equal("Urgent", named.Changes["notes"].After);
    }

    [Fact]
    public async Task Without_A_User_Store_Ids_Are_Returned_Unchanged()
    {
        var dto = GetReviewAuditQueryHandler.ToDto(Entry(nameof(ReviewAssigned), new() { ["assignedTo"] = Guid.NewGuid().ToString() }));

        var result = await GetReviewAuditQueryHandler.WithPeopleNamesAsync(new[] { dto }, Tenant, null, default);

        Assert.Same(dto, result.Single());
        Assert.False(dto.Changes.ContainsKey("notes"));
    }
}
