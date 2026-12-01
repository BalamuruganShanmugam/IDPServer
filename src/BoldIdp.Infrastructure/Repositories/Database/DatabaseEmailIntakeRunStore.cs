using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Email intake run history, "already imported" keys, the one-run-at-a-time lease and "run now" requests, all in the database,
/// so a restart does not re-import mail and several servers never run the same source at once.
/// </summary>
public sealed class DatabaseEmailIntakeRunStore : IEmailIntakeRunStore
{
    private const int MaxRunsPerSource = 200;
    private static readonly TimeSpan RunLease = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan KeepHandledKeysFor = TimeSpan.FromDays(90);
    private static readonly TimeSpan RequestPoll = TimeSpan.FromSeconds(2);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly SemaphoreSlim _signal = new(0);

    public DatabaseEmailIntakeRunStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveRunAsync(IntegrationSyncJob run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var sourceId = run.IntegrationSourceId;
        db.EmailIntakeRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(run).State = EntityState.Detached;

        // Keep only the newest runs per source, and forget handled keys for mail old enough to be gone from the inbox.
        var oldest = await db.EmailIntakeRuns.Where(x => x.IntegrationSourceId == sourceId)
            .OrderByDescending(x => EF.Property<long>(x, "Sequence")).Skip(MaxRunsPerSource).Select(x => (long?)EF.Property<long>(x, "Sequence")).FirstOrDefaultAsync(cancellationToken);
        if (oldest is { } cut)
        {
            await db.EmailIntakeRuns.Where(x => x.IntegrationSourceId == sourceId && EF.Property<long>(x, "Sequence") <= cut).ExecuteDeleteAsync(cancellationToken);
        }

        var cutoff = DateTime.UtcNow - KeepHandledKeysFor;
        await db.EmailIntakeHandled.Where(x => x.SourceId == sourceId && x.HandledAtUtc < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IntegrationSyncJob>> GetRunsAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var take = Math.Clamp(limit, 1, MaxRunsPerSource);
        return await db.EmailIntakeRuns.AsNoTracking().Where(x => x.IntegrationSourceId == sourceId)
            .OrderByDescending(x => EF.Property<long>(x, "Sequence")).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<bool> IsHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.EmailIntakeHandled.AnyAsync(x => x.SourceId == sourceId && x.DedupeKey == dedupeKey, cancellationToken);
    }

    public async Task MarkHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.EmailIntakeHandled.Add(new EmailIntakeHandledRow { SourceId = sourceId, DedupeKey = dedupeKey, HandledAtUtc = DateTime.UtcNow });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Already marked (for example by another instance).
        }
    }

    public bool TryBeginRun(Guid sourceId)
    {
        Ready();
        using var db = _contexts.CreateDbContext();
        EnsureState(db, sourceId);
        var now = DateTime.UtcNow;
        var until = now.Add(RunLease);
        return db.EmailIntakeStates
            .Where(x => x.SourceId == sourceId && (x.RunUntilUtc == null || x.RunUntilUtc <= now))
            .ExecuteUpdate(set => set.SetProperty(x => x.RunHolder, _instanceId).SetProperty(x => x.RunUntilUtc, until)) == 1;
    }

    public void EndRun(Guid sourceId)
    {
        Ready();
        using var db = _contexts.CreateDbContext();
        db.EmailIntakeStates.Where(x => x.SourceId == sourceId && x.RunHolder == _instanceId)
            .ExecuteUpdate(set => set.SetProperty(x => x.RunHolder, (Guid?)null).SetProperty(x => x.RunUntilUtc, (DateTime?)null));
    }

    public void RequestRun(Guid sourceId)
    {
        Ready();
        using (var db = _contexts.CreateDbContext())
        {
            EnsureState(db, sourceId);
            db.EmailIntakeStates.Where(x => x.SourceId == sourceId).ExecuteUpdate(set => set.SetProperty(x => x.RunRequested, true));
        }

        _signal.Release();
    }

    public IReadOnlyCollection<Guid> TakeRequestedRuns()
    {
        Ready();
        using var db = _contexts.CreateDbContext();
        var taken = new List<Guid>();
        foreach (var id in db.EmailIntakeStates.AsNoTracking().Where(x => x.RunRequested).Select(x => x.SourceId).ToList())
        {
            // Only the instance whose update succeeds takes the request, so two servers never run the same "run now" twice.
            if (db.EmailIntakeStates.Where(x => x.SourceId == id && x.RunRequested).ExecuteUpdate(set => set.SetProperty(x => x.RunRequested, false)) == 1)
            {
                taken.Add(id);
            }
        }

        return taken;
    }

    public async Task WaitForRequestAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return;
            }

            if (await _signal.WaitAsync(left < RequestPoll ? left : RequestPoll, cancellationToken))
            {
                // Drain extra signals so several clicks lead to one pass.
                while (_signal.CurrentCount > 0 && _signal.Wait(0))
                {
                }

                return;
            }

            // Another server may have received the request: check the database each slice.
            await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
            if (await db.EmailIntakeStates.AnyAsync(x => x.RunRequested, cancellationToken))
            {
                return;
            }
        }
    }

    private void Ready() => _store.EnsureDatabaseReadyAsync().GetAwaiter().GetResult();

    private static void EnsureState(BoldIdpDbContext db, Guid sourceId)
    {
        if (db.EmailIntakeStates.AsNoTracking().Any(x => x.SourceId == sourceId))
        {
            return;
        }

        try
        {
            db.EmailIntakeStates.Add(new EmailIntakeStateRow { SourceId = sourceId });
            db.SaveChanges();
        }
        catch (DbUpdateException)
        {
            // Created by another instance at the same moment.
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }
}
