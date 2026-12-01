using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Authorization;

/// <summary>Answers whether a user holds the Reviewer role in a tenant (assignment targets, S-004R §2.7).</summary>
public interface IReviewerRoleLookup
{
    Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>Tenant-scoped review access (S-004R §10): another tenant's review is reported as not found (404).</summary>
public sealed class ReviewTenantGuard
{
    private readonly IReviewRepository _reviews;
    private readonly IReviewerRoleLookup _reviewers;

    public ReviewTenantGuard(IReviewRepository reviews, IReviewerRoleLookup reviewers)
    {
        _reviews = reviews;
        _reviewers = reviewers;
    }

    public async Task<Review> GetReviewAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default) =>
        await _reviews.GetAsync(tenantId, reviewId, cancellationToken) ?? throw new ReviewNotFoundException(reviewId);

    /// <summary>Throws a 422 when the target is not a Reviewer of the tenant.</summary>
    public async Task EnsureAssignableReviewerAsync(Guid tenantId, Guid reviewerId, string fieldName, CancellationToken cancellationToken = default)
    {
        if (!await _reviewers.IsReviewerAsync(tenantId, reviewerId, cancellationToken))
        {
            throw new ReviewUnprocessableException(
                "The target user is not a reviewer of this tenant.",
                new[] { new Contracts.ValidationErrorDto(fieldName, "User must belong to the tenant and hold the Reviewer role.", "NotAReviewer") });
        }
    }
}
