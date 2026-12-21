using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>Phase 1 (process-local) review store. Replaceable by an EF Core repository without Application changes (WP-S004R-02R).</summary>
public sealed class InMemoryReviewRepository : IReviewRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, Review> _reviews = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "review";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(Review);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _reviews.Values.Select(review => new BoldIdp.Infrastructure.Persistence.PersistentItem(review.Id.ToString("D"), review.TenantId, review)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var review in items.Select(item => item.Entity).OfType<Review>())
        {
            _reviews[review.Id] = review;
        }
    }

    public void Clear() => _reviews.Clear();

    public Task SaveAsync(Review review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (!_reviews.TryAdd(review.Id, review))
        {
            throw new InvalidOperationException($"Review '{review.Id}' already exists.");
        }

        return Task.CompletedTask;
    }

    public Task<Review?> GetAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Find(tenantId, reviewId));

    public Task<bool> UpdateAsync(Review review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        var existing = Find(review.TenantId, review.Id);
        return Task.FromResult(existing is not null && _reviews.TryUpdate(review.Id, review, existing));
    }

    public Task<bool> DeleteAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        var existing = Find(tenantId, reviewId);
        return Task.FromResult(existing is not null && _reviews.TryRemove(new KeyValuePair<Guid, Review>(reviewId, existing)));
    }

    public Task<bool> ExistsAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Find(tenantId, reviewId) is not null);

    public Task<IReadOnlyCollection<Review>> GetByDocumentIdAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<Review> result = _reviews.Values
            .Where(r => r.DocumentId == documentId && r.TenantId == tenantId)
            .OrderByDescending(r => r.UpdatedAt)
            .ThenBy(r => r.Id)
            .ToArray();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyCollection<Review>> ListAsync(Guid tenantId, ReviewStatus? status = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<Review> result = _reviews.Values
            .Where(r => r.TenantId == tenantId && (status is null || r.ReviewStatus == status))
            .OrderByDescending(r => r.UpdatedAt)
            .ThenBy(r => r.Id)
            .ToArray();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<(Guid TenantId, Guid ReviewId)>> ListLockedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<(Guid, Guid)>>(_reviews.Values.Where(r => r.Lock is not null).Select(r => (r.TenantId, r.Id)).ToList());

    private Review? Find(Guid tenantId, Guid reviewId) =>
        _reviews.TryGetValue(reviewId, out var review) && review.TenantId == tenantId ? review : null;
}
