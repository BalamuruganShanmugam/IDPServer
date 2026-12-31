using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Processing;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Processing jobs, one real column per property. Read and written on every call (no in-process copy).</summary>
public sealed class DatabaseProcessingJobRepository : IProcessingJobRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseProcessingJobRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) => UpsertAsync(job, cancellationToken);

    public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) => UpsertAsync(job, cancellationToken);

    public async Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(x => x.JobId == jobId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ProcessingJobs.AsNoTracking().Where(x => x.Status == "Queued").ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ProcessingJobs.AsNoTracking().ToListAsync(cancellationToken);
    }

    private async Task UpsertAsync(DocumentProcessingJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var db = await OpenAsync(cancellationToken);

        // The caller's object is never attached to this context; its values are copied onto the stored row.
        var entry = await db.ProcessingJobs.FirstOrDefaultAsync(x => x.JobId == job.JobId, cancellationToken);
        if (entry is null)
        {
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        // A worker that lost its lease can still write its older copy; the count of starts never goes down.
        var attempts = Math.Max(entry.AttemptCount, job.AttemptCount);
        db.Entry(entry).CurrentValues.SetValues(job);
        entry.AttemptCount = attempts;

        // The worker that claimed the job keeps it by updating it (the lease is renewed); a finished job is released.
        var claim = db.Entry(entry).Property<DateTime?>("ClaimedUntilUtc");
        var finished = string.Equals(job.Status, "Completed", StringComparison.OrdinalIgnoreCase) || string.Equals(job.Status, "Failed", StringComparison.OrdinalIgnoreCase);
        if (finished || (string.Equals(job.Status, "Queued", StringComparison.OrdinalIgnoreCase) && claim.CurrentValue is null))
        {
            claim.CurrentValue = null;
            db.Entry(entry).Property<Guid?>("ClaimedBy").CurrentValue = null;
        }
        else if (claim.CurrentValue is not null)
        {
            claim.CurrentValue = DateTime.UtcNow.Add(Bold.IDP.Infrastructure.Queues.DatabaseBackgroundJobQueue.Lease);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
