using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Abstractions.Repositories;

/// <summary>
/// At most one active lock per review. An expired lock is treated as absent. Time is supplied by the caller (UTC).
/// Phase 1 implementations are process-local; they do not coordinate across server instances.
/// </summary>
public interface IReviewLockRepository
{
    /// <summary>Acquires (or, for the current owner, renews) the lock. Returns null when another user holds an unexpired lock.</summary>
    Task<ReviewLock?> AcquireLockAsync(Guid reviewId, Guid userId, TimeSpan duration, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Extends the owner's unexpired lock. Returns null when absent, expired or owned by someone else.</summary>
    Task<ReviewLock?> RenewLockAsync(Guid reviewId, Guid userId, TimeSpan duration, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Releases the lock if <paramref name="userId"/> owns it, or when <paramref name="force"/> is true. Returns false otherwise.</summary>
    Task<bool> ReleaseLockAsync(Guid reviewId, Guid userId, bool force, CancellationToken cancellationToken = default);

    Task<ReviewLock?> GetActiveLockAsync(Guid reviewId, DateTime now, CancellationToken cancellationToken = default);

    Task<bool> IsLockedAsync(Guid reviewId, DateTime now, CancellationToken cancellationToken = default);
}
