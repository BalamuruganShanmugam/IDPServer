using System.Collections.Concurrent;
using BoldIdp.Application.Reviews.Audit;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

public sealed class InMemoryReviewFailedEventStore : IReviewFailedEventStore
{
    private readonly ConcurrentQueue<FailedEventRecord> _records = new();

    public Task RecordAsync(FailedEventRecord record, CancellationToken cancellationToken = default)
    {
        _records.Enqueue(record);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FailedEventRecord>> ListRetryableAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FailedEventRecord>>(_records.Where(r => r.State == FailedEventState.PendingRetry).ToList());

    public Task<IReadOnlyList<FailedEventRecord>> GetFailedEventsAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default)
    {
        InMemoryTenantGuard.Require(tenantId);
        return Task.FromResult<IReadOnlyList<FailedEventRecord>>(_records.Where(r => r.Event.TenantId == tenantId && (reviewId is null || r.Event.ReviewId == reviewId)).ToList());
    }

    // The retry worker changes the same object the queue holds, so there is nothing more to save.
    public Task UpdateAsync(FailedEventRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class InMemoryReviewDeadLetterStore : IReviewDeadLetterStore
{
    private readonly ConcurrentQueue<ReviewDeadLetter> _items = new();

    public Task AddAsync(ReviewDeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        _items.Enqueue(deadLetter);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ReviewDeadLetter>> GetDeadLettersAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default)
    {
        InMemoryTenantGuard.Require(tenantId);
        return Task.FromResult<IReadOnlyList<ReviewDeadLetter>>(_items.Where(d => d.Event.TenantId == tenantId && (reviewId is null || d.Event.ReviewId == reviewId)).ToList());
    }
}

internal static class InMemoryTenantGuard
{
    public static void Require(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required; cross-tenant queries are not allowed.", nameof(tenantId));
        }
    }
}
