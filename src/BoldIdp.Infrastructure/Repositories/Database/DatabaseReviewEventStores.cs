using System.Runtime.CompilerServices;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Review event outbox. Publishing writes a row; the consumer claims one row at a time with a lease and marks it processed when it
/// asks for the next event. If a server stops mid-event the lease runs out and any instance processes the event again, so events
/// are delivered at least once and are never lost or stuck on one server.
/// </summary>
public sealed class DatabaseReviewEventOutbox : IReviewEventPublisher, IReviewEventSource
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KeepProcessedFor = TimeSpan.FromDays(7);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly SemaphoreSlim _wake = new(0);

    public DatabaseReviewEventOutbox(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.ReviewEventOutbox.Add(new ReviewEventOutboxRow
        {
            Id = Guid.NewGuid(),
            ReviewId = domainEvent.ReviewId,
            TenantId = domainEvent.TenantId,
            EventType = domainEvent.GetType().Name,
            Payload = ReviewEventSerializer.Serialize(_serializer, domainEvent),
            CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        _wake.Release(); // wakes a consumer in this process at once; other servers pick it up on their next poll
    }

    public async IAsyncEnumerable<ReviewDomainEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        var lastPurge = DateTime.MinValue;
        long? previous = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            // The consumer came back for the next event, so it finished the previous one.
            if (previous is { } done)
            {
                await MarkProcessedAsync(done, cancellationToken);
                previous = null;
            }

            if (DateTime.UtcNow - lastPurge > TimeSpan.FromHours(1))
            {
                lastPurge = DateTime.UtcNow;
                await PurgeAsync(cancellationToken);
            }

            var claimed = await ClaimNextAsync(cancellationToken);
            if (claimed is null)
            {
                try
                {
                    await _wake.WaitAsync(PollInterval, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }

                continue;
            }

            ReviewDomainEvent domainEvent;
            try
            {
                domainEvent = ReviewEventSerializer.Deserialize(_serializer, claimed.Payload);
            }
            catch (Exception)
            {
                // A stored event this build cannot read would block the queue forever; park it as processed (the row is kept for inspection).
                await MarkProcessedAsync(claimed.Sequence, cancellationToken);
                continue;
            }

            previous = claimed.Sequence;
            yield return domainEvent;
        }
    }

    private async Task<ReviewEventOutboxRow?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var now = DateTime.UtcNow;
            var candidate = await db.ReviewEventOutbox.AsNoTracking()
                .Where(x => x.ProcessedAtUtc == null && (x.ClaimedUntilUtc == null || x.ClaimedUntilUtc <= now))
                .OrderBy(x => x.Sequence)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate is null)
            {
                return null;
            }

            var until = now.Add(Lease);
            var won = await db.ReviewEventOutbox
                .Where(x => x.Sequence == candidate.Sequence && x.ProcessedAtUtc == null && (x.ClaimedUntilUtc == null || x.ClaimedUntilUtc <= now))
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.ClaimedUntilUtc, until).SetProperty(x => x.ClaimedBy, _instanceId), cancellationToken);
            if (won == 1)
            {
                return candidate;
            }
            // Another instance claimed it between the read and the update; look for the next one.
        }

        return null;
    }

    private async Task MarkProcessedAsync(long sequence, CancellationToken cancellationToken)
    {
        await using var db = await _contexts.CreateDbContextAsync(CancellationToken.None);
        var at = DateTime.UtcNow;
        await db.ReviewEventOutbox.Where(x => x.Sequence == sequence)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ProcessedAtUtc, at).SetProperty(x => x.ClaimedUntilUtc, (DateTime?)null), CancellationToken.None);
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var cutoff = DateTime.UtcNow - KeepProcessedFor;
        await db.ReviewEventOutbox.Where(x => x.ProcessedAtUtc != null && x.ProcessedAtUtc < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Events that were audited but could not be published, retried by the retry worker. Every field is a column; the event is JSON.</summary>
public sealed class DatabaseReviewFailedEventStore : IReviewFailedEventStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;

    public DatabaseReviewFailedEventStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task RecordAsync(FailedEventRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = new FailedReviewEventRow { Id = record.Id };
        Fill(row, record);
        db.FailedReviewEvents.Add(row);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(FailedEventRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var state = (int)record.State;
        await db.FailedReviewEvents.Where(x => x.Id == record.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, state).SetProperty(x => x.Attempts, record.Attempts), cancellationToken);
    }

    public async Task<IReadOnlyList<FailedEventRecord>> ListRetryableAsync(CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var pending = (int)FailedEventState.PendingRetry;
        var rows = await db.FailedReviewEvents.AsNoTracking().Where(x => x.State == pending).OrderBy(x => x.FailedAtUtc).ToListAsync(cancellationToken);
        return rows.Select(Read).ToList();
    }

    public async Task<IReadOnlyList<FailedEventRecord>> GetFailedEventsAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required; cross-tenant queries are not allowed.", nameof(tenantId));
        }

        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var query = db.FailedReviewEvents.AsNoTracking().Where(x => x.TenantId == tenantId);
        if (reviewId is { } id)
        {
            query = query.Where(x => x.ReviewId == id);
        }

        var rows = await query.OrderBy(x => x.FailedAtUtc).ToListAsync(cancellationToken);
        return rows.Select(Read).ToList();
    }

    private void Fill(FailedReviewEventRow row, FailedEventRecord record)
    {
        row.TenantId = record.Event.TenantId;
        row.ReviewId = record.Event.ReviewId;
        row.EventType = record.Event.GetType().Name;
        row.EventJson = ReviewEventSerializer.Serialize(_serializer, record.Event);
        row.CorrelationId = record.CorrelationId;
        row.Error = record.Error;
        row.ErrorType = record.ErrorType;
        row.Transient = record.Transient;
        row.Attempts = record.Attempts;
        row.State = (int)record.State;
        row.FailedAtUtc = record.FailedAtUtc;
    }

    private FailedEventRecord Read(FailedReviewEventRow row) => new()
    {
        Id = row.Id,
        Event = ReviewEventSerializer.Deserialize(_serializer, row.EventJson),
        CorrelationId = row.CorrelationId,
        Error = row.Error,
        ErrorType = row.ErrorType,
        Transient = row.Transient,
        FailedAtUtc = DateTime.SpecifyKind(row.FailedAtUtc, DateTimeKind.Utc),
        Attempts = row.Attempts,
        State = (FailedEventState)row.State
    };
}

/// <summary>Events that exhausted their retries or failed permanently. Every field is a column; the event is JSON.</summary>
public sealed class DatabaseReviewDeadLetterStore : IReviewDeadLetterStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;

    public DatabaseReviewDeadLetterStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task AddAsync(ReviewDeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deadLetter);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.ReviewDeadLetters.Add(new ReviewDeadLetterRow
        {
            Id = deadLetter.Id,
            TenantId = deadLetter.Event.TenantId,
            ReviewId = deadLetter.Event.ReviewId,
            EventType = deadLetter.Event.GetType().Name,
            EventJson = ReviewEventSerializer.Serialize(_serializer, deadLetter.Event),
            Reason = deadLetter.Reason,
            ErrorType = deadLetter.ErrorType,
            LastError = deadLetter.LastError,
            Attempts = deadLetter.Attempts,
            DeadLetteredAtUtc = deadLetter.DeadLetteredAtUtc
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReviewDeadLetter>> GetDeadLettersAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required; cross-tenant queries are not allowed.", nameof(tenantId));
        }

        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var query = db.ReviewDeadLetters.AsNoTracking().Where(x => x.TenantId == tenantId);
        if (reviewId is { } id)
        {
            query = query.Where(x => x.ReviewId == id);
        }

        var rows = await query.OrderBy(x => x.Sequence).ToListAsync(cancellationToken);
        return rows.Select(row => new ReviewDeadLetter
        {
            Id = row.Id,
            Event = ReviewEventSerializer.Deserialize(_serializer, row.EventJson),
            Reason = row.Reason,
            ErrorType = row.ErrorType,
            LastError = row.LastError,
            Attempts = row.Attempts,
            DeadLetteredAtUtc = DateTime.SpecifyKind(row.DeadLetteredAtUtc, DateTimeKind.Utc)
        }).ToList();
    }
}
