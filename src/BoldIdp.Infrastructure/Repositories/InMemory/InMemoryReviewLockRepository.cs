using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>
/// Phase 1 lock store, keyed by review id (one lock per review). LIMITATION: locks live in this process only;
/// they are not shared across server instances and are lost on restart. A database-backed implementation
/// (WP-S004R-02R) replaces the storage and keeps this contract.
/// </summary>
public sealed class InMemoryReviewLockRepository : IReviewLockRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, ReviewLock> _locks = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "review-lock";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(ReviewLock);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _locks.Select(entry => new BoldIdp.Infrastructure.Persistence.PersistentItem(entry.Key.ToString("D"), null, entry.Value)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var item in items)
        {
            if (Guid.TryParse(item.Id, out var reviewId) && item.Entity is ReviewLock reviewLock)
            {
                _locks[reviewId] = reviewLock;
            }
        }
    }

    public Task<ReviewLock?> AcquireLockAsync(Guid reviewId, Guid userId, TimeSpan duration, DateTime now, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (!_locks.TryGetValue(reviewId, out var current))
            {
                var created = new ReviewLock(userId, now, now.Add(duration));
                if (_locks.TryAdd(reviewId, created))
                {
                    return Task.FromResult<ReviewLock?>(created);
                }

                continue;
            }

            var ownedAndActive = current.LockedBy == userId && !current.IsExpired(now);
            if (!current.IsExpired(now) && !ownedAndActive)
            {
                return Task.FromResult<ReviewLock?>(null);
            }

            var next = new ReviewLock(userId, ownedAndActive ? current.AcquiredAt : now, now.Add(duration));
            if (_locks.TryUpdate(reviewId, next, current))
            {
                return Task.FromResult<ReviewLock?>(next);
            }
        }
    }

    public Task<ReviewLock?> RenewLockAsync(Guid reviewId, Guid userId, TimeSpan duration, DateTime now, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (!_locks.TryGetValue(reviewId, out var current) || current.LockedBy != userId || current.IsExpired(now))
            {
                return Task.FromResult<ReviewLock?>(null);
            }

            var next = current with { ExpiresAt = now.Add(duration) };
            if (_locks.TryUpdate(reviewId, next, current))
            {
                return Task.FromResult<ReviewLock?>(next);
            }
        }
    }

    public Task<bool> ReleaseLockAsync(Guid reviewId, Guid userId, bool force, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (!_locks.TryGetValue(reviewId, out var current))
            {
                return Task.FromResult(false);
            }

            if (current.LockedBy != userId && !force)
            {
                return Task.FromResult(false);
            }

            if (_locks.TryRemove(new KeyValuePair<Guid, ReviewLock>(reviewId, current)))
            {
                return Task.FromResult(true);
            }
        }
    }

    public Task<ReviewLock?> GetActiveLockAsync(Guid reviewId, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!_locks.TryGetValue(reviewId, out var current))
        {
            return Task.FromResult<ReviewLock?>(null);
        }

        if (current.IsExpired(now))
        {
            _locks.TryRemove(new KeyValuePair<Guid, ReviewLock>(reviewId, current));
            return Task.FromResult<ReviewLock?>(null);
        }

        return Task.FromResult<ReviewLock?>(current);
    }

    public async Task<bool> IsLockedAsync(Guid reviewId, DateTime now, CancellationToken cancellationToken = default) =>
        await GetActiveLockAsync(reviewId, now, cancellationToken) is not null;
}
