using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Bold.IDP.Infrastructure.Queues;

/// <summary>
/// Processing-job queue backed by the job table. A job row is already saved as Queued when it is created, so the table is the queue:
/// a worker claims the next runnable job with one conditional update and a lease. While the job runs, every stage update extends the
/// lease (see DatabaseProcessingJobRepository); if the server dies the lease runs out and any server claims the job again.
/// Several servers can run workers on one database, and each job is handed to one worker at a time.
/// </summary>
public sealed class DatabaseBackgroundJobQueue : IBackgroundJobQueue
{
    /// <summary>How long a claim lasts without a stage update. Must be longer than the slowest single stage (OCR, extraction).</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly SemaphoreSlim _wake = new(0);

    public DatabaseBackgroundJobQueue(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public bool ReclaimsUnfinishedJobs => true;

    /// <summary>The job row is already stored as Queued by the caller; this only wakes a worker in this process so it does not wait for the next poll.</summary>
    public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        _wake.Release();
        return Task.CompletedTask;
    }

    public async Task<Guid> DequeueAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ClaimNextAsync(cancellationToken) is { } jobId)
            {
                return jobId;
            }

            await _wake.WaitAsync(PollInterval, cancellationToken);
        }
    }

    private async Task<Guid?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var now = DateTime.UtcNow;
            // Runnable: waiting (Queued), or started but its worker stopped renewing the lease (Processing with an old or no claim).
            var candidate = await db.ProcessingJobs.AsNoTracking()
                .Where(x => (x.Status == "Queued" || x.Status == "Processing")
                    && (EF.Property<DateTime?>(x, "ClaimedUntilUtc") == null || EF.Property<DateTime?>(x, "ClaimedUntilUtc") <= now))
                .OrderBy(x => x.CreatedAtUtc)
                .Select(x => x.JobId)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate == Guid.Empty)
            {
                return null;
            }

            var until = now.Add(Lease);
            var won = await db.ProcessingJobs
                .Where(x => x.JobId == candidate && (x.Status == "Queued" || x.Status == "Processing")
                    && (EF.Property<DateTime?>(x, "ClaimedUntilUtc") == null || EF.Property<DateTime?>(x, "ClaimedUntilUtc") <= now))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => EF.Property<DateTime?>(x, "ClaimedUntilUtc"), (DateTime?)until)
                    .SetProperty(x => EF.Property<Guid?>(x, "ClaimedBy"), (Guid?)_instanceId), cancellationToken);
            if (won == 1)
            {
                return candidate;
            }
            // Another server claimed it between the read and the update; look for the next job.
        }

        return null;
    }
}
