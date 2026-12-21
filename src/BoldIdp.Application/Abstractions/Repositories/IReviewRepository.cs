using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Abstractions.Repositories;

/// <summary>Review aggregate store. Every call is tenant-scoped; a review of another tenant is reported as not found.</summary>
public interface IReviewRepository
{
    /// <summary>Stores a new review. Throws <see cref="InvalidOperationException"/> if the id already exists.</summary>
    Task SaveAsync(Review review, CancellationToken cancellationToken = default);

    Task<Review?> GetAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>Replaces an existing review. Returns false when it does not exist for the tenant.</summary>
    Task<bool> UpdateAsync(Review review, CancellationToken cancellationToken = default);

    /// <summary>Returns false when the review does not exist for the tenant.</summary>
    Task<bool> DeleteAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>Ids of reviews (all tenants) that currently hold a lock. Used by the expiry job; each is re-checked under its own gate.</summary>
    Task<IReadOnlyList<(Guid TenantId, Guid ReviewId)>> ListLockedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<(Guid, Guid)>>(Array.Empty<(Guid, Guid)>());

    Task<bool> ExistsAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>Reviews of one document (tenant-scoped), newest first. Avoids enumerating the tenant's whole review set at call sites.</summary>
    Task<IReadOnlyCollection<Review>> GetByDocumentIdAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Lists the tenant's reviews, newest first (UpdatedAt, then Id), optionally filtered by status.</summary>
    Task<IReadOnlyCollection<Review>> ListAsync(Guid tenantId, ReviewStatus? status = null, CancellationToken cancellationToken = default);

    /// <summary>True when the tenant has a NeedsReview/InReview review for this extraction.</summary>
    async Task<bool> HasActiveForExtractionAsync(Guid tenantId, Guid extractionId, CancellationToken cancellationToken = default) =>
        (await ListAsync(tenantId, null, cancellationToken)).Any(r => r.ExtractionId == extractionId && r.ReviewStatus is ReviewStatus.NeedsReview or ReviewStatus.InReview);

    /// <summary>True when the tenant has a NeedsReview/InReview review for this document.</summary>
    async Task<bool> HasActiveForDocumentAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default) =>
        (await ListAsync(tenantId, null, cancellationToken)).Any(r => r.DocumentId == documentId && r.ReviewStatus is ReviewStatus.NeedsReview or ReviewStatus.InReview);

    /// <summary>One page of the review queue. Stores that can filter, sort and page themselves (the database) override this; the default does it in memory.</summary>
    async Task<ReviewQueuePage> QueryQueueAsync(Guid tenantId, ReviewQueueCriteria criteria, CancellationToken cancellationToken = default)
    {
        var all = ReviewQueueFilter.InSchemas(await ListAsync(tenantId, null, cancellationToken), criteria.SchemaNames);
        var filtered = ReviewQueueFilter.Apply(all, criteria.Statuses, criteria.Reasons, criteria.AssignedTo, criteria.Search, criteria.UpdatedFrom, criteria.UpdatedTo);
        var ordered = ReviewQueueOrdering.Order(filtered, criteria.SortBy, criteria.Descending).ToList();
        var items = ordered.Skip((criteria.Page - 1) * criteria.PageSize).Take(criteria.PageSize).ToList();
        return new ReviewQueuePage(items, ordered.Count);
    }

    /// <summary>Counts and timings for the review statistics screen.</summary>
    Task<ReviewStatsData> GetStatsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        GetStatsAsync(tenantId, null, cancellationToken);

    /// <summary>Counts and timings, limited to reviews of the given schemas (null: all schemas).</summary>
    async Task<ReviewStatsData> GetStatsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames, CancellationToken cancellationToken = default)
    {
        var all = ReviewQueueFilter.InSchemas(await ListAsync(tenantId, null, cancellationToken), schemaNames).ToList();
        var byStatus = Enum.GetValues<ReviewStatus>().ToDictionary(x => x, x => all.Count(r => r.ReviewStatus == x));
        var byReason = Enum.GetValues<ReviewReason>().ToDictionary(x => x, x => all.Count(r => r.ReviewReason == x || r.Reasons.Contains(x)));
        var durations = all
            .Where(r => r.IsTerminal && r.StartedAt is not null && r.CompletedAt is not null)
            .Select(r => (r.CompletedAt!.Value - r.StartedAt!.Value).TotalSeconds)
            .ToList();
        var oldest = all.Where(r => r.ReviewStatus == ReviewStatus.NeedsReview).Select(r => (DateTime?)r.CreatedAt).Min();
        return new ReviewStatsData(byStatus, byReason, durations, oldest);
    }
}

/// <summary>Thrown by <see cref="IReviewRepository.SaveAsync"/> when another active review already exists for the same extraction (the database refuses the second one, even across servers).</summary>
public sealed class DuplicateActiveReviewException(Guid extractionId)
    : InvalidOperationException($"An active review already exists for extraction '{extractionId}'.");
