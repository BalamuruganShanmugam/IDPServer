using BoldIdp.Application.Reviews.Authorization;

namespace BoldIdp.UnitTests;

/// <summary>For tests that are not about assignment: accepts every user as a reviewer.</summary>
internal sealed class PlaceholderReviewerRoleLookup : IReviewerRoleLookup
{
    public Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
