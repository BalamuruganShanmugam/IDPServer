using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Export jobs, one real column per property. Read and written on every call.</summary>
public sealed class DatabaseExportJobRepository : IExportJobRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseExportJobRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(ExportJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.ExportJobs.FirstOrDefaultAsync(x => x.Id == job.Id, cancellationToken);
        if (stored is not null)
        {
            var entry = db.Entry(stored);
            entry.CurrentValues.SetValues(job);
            // The saved mapping changes only through ReplaceMappingAsync: a running export must not put an older one back.
            entry.Property(x => x.MappingSnapshot).CurrentValue = entry.Property(x => x.MappingSnapshot).OriginalValue;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        db.ExportJobs.Add(job);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A document has one export job per destination (unique index). If another instance created it first, this event was already handled.
            db.ChangeTracker.Clear();
            if (await db.ExportJobs.AsNoTracking().AnyAsync(x => x.DocumentId == job.DocumentId && x.DestinationId == job.DestinationId && x.DestinationId != "", cancellationToken))
            {
                return;
            }

            throw;
        }
    }

    public async Task<ExportJob?> GetAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == exportJobId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<ExportJob>> UnfinishedAsync(string destinationId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().Where(x => x.DestinationId == destinationId && x.Status != ExportStatus.Exported).ToListAsync(cancellationToken);
    }

    public async Task SaveMissingMappingAsync(string destinationId, string schemaId, string mapping, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.ExportJobs.Where(x => x.DestinationId == destinationId && x.SchemaId == schemaId && x.Status != ExportStatus.Exported && x.MappingSnapshot == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.MappingSnapshot, mapping), cancellationToken);
    }

    public async Task ReplaceMappingAsync(Guid exportJobId, string mapping, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.ExportJobs.Where(x => x.Id == exportJobId && x.Status != ExportStatus.Exported)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.MappingSnapshot, mapping), cancellationToken);
    }

    public Task<ExportJobPage> QueryAsync(ExportStatus? status, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        QueryAsync(status, documentId, null, page, pageSize, cancellationToken);

    public async Task<ExportJobPage> QueryAsync(ExportStatus? status, Guid? documentId, IReadOnlyCollection<Guid>? documentIds, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var query = db.ExportJobs.AsNoTracking().AsQueryable();
        if (documentIds is not null)
        {
            var ids = documentIds.ToArray();
            query = query.Where(x => ids.Contains(x.DocumentId));
        }

        if (status is { } wanted)
        {
            query = query.Where(x => x.Status == wanted);
        }

        if (documentId is { } document)
        {
            query = query.Where(x => x.DocumentId == document);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(x => x.CreatedOn).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new ExportJobPage(rows, total);
    }

    public async Task<IReadOnlyCollection<ExportState>> StatesAsync(Guid? documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().Where(x => documentId == null || x.DocumentId == documentId)
            .Select(x => new ExportState(x.Id, x.DocumentId, x.DestinationId, x.Status, x.CreatedOn)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<ExportStatus, int>> CountByStatusAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var counts = await db.ExportJobs.AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        return counts.ToDictionary(row => row.Key, row => row.Count);
    }

    public async Task<IReadOnlyCollection<ExportJob>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().Where(x => x.DocumentId == documentId).OrderBy(x => x.CreatedOn).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<ExportJob>> GetByStatusAsync(ExportStatus status, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().Where(x => x.Status == status).OrderBy(x => x.CreatedOn).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<ExportJob>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.ExportJobs.AsNoTracking().OrderBy(x => x.CreatedOn).ToListAsync(cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}

/// <summary>Delivery records (one per attempt), one real column per property.</summary>
public sealed class DatabaseDeliveryRecordRepository : IDeliveryRecordRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseDeliveryRecordRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(DeliveryRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var stored = await db.DeliveryRecords.FirstOrDefaultAsync(x => x.Id == record.Id, cancellationToken);
        if (stored is null)
        {
            db.DeliveryRecords.Add(record);
        }
        else
        {
            db.Entry(stored).CurrentValues.SetValues(record);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<DeliveryRecord>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.DeliveryRecords.AsNoTracking().Where(x => x.ExportJobId == exportJobId).OrderBy(x => x.Attempt).ThenBy(x => x.StartedAt).ToListAsync(cancellationToken);
    }
}

/// <summary>Append-only delivery attempts, one real column per property.</summary>
public sealed class DatabaseDeliveryAttemptRepository : IDeliveryAttemptRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseDeliveryAttemptRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task AddAsync(DeliveryAttempt attempt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.DeliveryAttempts.Add(attempt);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<DeliveryAttempt>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.DeliveryAttempts.AsNoTracking().Where(x => x.ExportJobId == exportJobId)
            .OrderBy(x => x.StartedAt).ThenBy(x => x.AttemptNumber).ThenBy(x => EF.Property<long>(x, "Sequence")).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<DeliveryAttempt>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.DeliveryAttempts.AsNoTracking()
            .OrderBy(x => x.StartedAt).ThenBy(x => x.AttemptNumber).ThenBy(x => EF.Property<long>(x, "Sequence")).ToListAsync(cancellationToken);
    }
}

/// <summary>Append-only export lifecycle events, one real column per property.</summary>
public sealed class DatabaseExportEventRepository : IExportEventRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseExportEventRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task AddAsync(ExportEvent exportEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exportEvent);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.ExportEvents.Add(exportEvent);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<ExportEvent>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.ExportEvents.AsNoTracking().Where(x => x.ExportJobId == exportJobId).OrderBy(x => EF.Property<long>(x, "Sequence")).ToListAsync(cancellationToken);
    }
}

/// <summary>
/// Export execution lock shared by all server instances. Acquiring is one conditional statement (insert, or take over only an
/// expired lock). The holder renews the lock on a timer while it runs; if the process dies the lock expires and another
/// instance can run the job. <see cref="TryAcquire"/> is synchronous because the interface is.
/// </summary>
public sealed class DatabaseExportExecutionLock : IExportExecutionLock
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseExportExecutionLock(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public IDisposable? TryAcquire(Guid exportJobId)
    {
        _store.EnsureDatabaseReadyAsync().GetAwaiter().GetResult();
        var holder = Guid.NewGuid();
        using var db = _contexts.CreateDbContext();
        var now = DateTime.UtcNow;

        var taken = db.ExportExecutionLocks
            .Where(x => x.ExportJobId == exportJobId && x.ExpiresAtUtc <= now)
            .ExecuteUpdate(set => set.SetProperty(x => x.HolderId, holder).SetProperty(x => x.ExpiresAtUtc, now.Add(Lease)));
        if (taken == 0)
        {
            try
            {
                db.ExportExecutionLocks.Add(new ExportExecutionLockRow { ExportJobId = exportJobId, HolderId = holder, ExpiresAtUtc = now.Add(Lease) });
                db.SaveChanges();
            }
            catch (DbUpdateException)
            {
                return null; // Another instance holds an unexpired lock.
            }
        }

        return new Lease_(_contexts, exportJobId, holder);
    }

    private sealed class Lease_ : IDisposable
    {
        private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
        private readonly Guid _exportJobId;
        private readonly Guid _holder;
        private readonly Timer _renew;
        private int _released;

        public Lease_(IDbContextFactory<BoldIdpDbContext> contexts, Guid exportJobId, Guid holder)
        {
            _contexts = contexts;
            _exportJobId = exportJobId;
            _holder = holder;
            _renew = new Timer(_ => Renew(), null, Lease / 3, Lease / 3);
        }

        private void Renew()
        {
            if (Volatile.Read(ref _released) != 0) return;
            try
            {
                using var db = _contexts.CreateDbContext();
                var until = DateTime.UtcNow.Add(Lease);
                db.ExportExecutionLocks.Where(x => x.ExportJobId == _exportJobId && x.HolderId == _holder)
                    .ExecuteUpdate(set => set.SetProperty(x => x.ExpiresAtUtc, until));
            }
            catch
            {
                // A missed renewal only lets the lease run out earlier; the next tick tries again.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _renew.Dispose();
            using var db = _contexts.CreateDbContext();
            db.ExportExecutionLocks.Where(x => x.ExportJobId == _exportJobId && x.HolderId == _holder).ExecuteDelete();
        }
    }
}
