using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>
/// Moves aggregates between the in-memory repositories and the database.
/// <list type="bullet">
/// <item>Start-up: waits for the database, applies EF Core migrations, then loads each collection.</item>
/// <item>Running: <see cref="FlushAsync"/> writes only aggregates whose JSON changed (SHA-256), and deletes removed ones.</item>
/// </list>
/// Rows that cannot be read back are kept untouched in the database (never deleted) and reported in the log.
/// </summary>
public sealed class PersistentStateStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contextFactory;
    private readonly PersistenceSerializer _serializer;
    private readonly DatabaseOptions _options;
    private readonly DatabaseProvider _provider;
    private readonly ILogger<PersistentStateStore> _logger;

    private readonly ConcurrentDictionary<StoreKey, string> _persistedHashes = new();
    private readonly ConcurrentDictionary<StoreKey, byte> _unreadable = new();
    private readonly ConcurrentDictionary<StoreKey, int> _serializationFailures = new();
    private readonly SemaphoreSlim _initializeLock = new(1, 1);
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private volatile bool _databaseReady;

    public PersistentStateStore(
        IDbContextFactory<BoldIdpDbContext> contextFactory,
        PersistenceSerializer serializer,
        IOptions<DatabaseOptions> options,
        ILogger<PersistentStateStore> logger)
    {
        _contextFactory = contextFactory;
        _serializer = serializer;
        _options = options.Value;
        _provider = DatabaseProviderResolver.Resolve(_options);
        _logger = logger;
    }

    /// <summary>Waits for the database (with retries), then applies the EF Core migrations (see <see cref="DatabaseMigrator"/>).</summary>
    public async Task EnsureDatabaseReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_databaseReady)
        {
            return;
        }

        await _initializeLock.WaitAsync(cancellationToken);
        try
        {
            if (_databaseReady)
            {
                return;
            }

            var attempts = Math.Max(1, _options.StartupRetryCount);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

                    // EF Core migrations (code first): creates the database if it does not exist and applies any migration
                    // not yet recorded in __EFMigrationsHistory. Other tables in the database are never touched.
                    var applied = await DatabaseMigrator.MigrateAsync(db, _provider, _options.ApplyMigrationsOnStartup, _logger, cancellationToken);

                    _databaseReady = true;
                    _logger.LogInformation(
                        "Database ready: provider {DatabaseProvider}, {MigrationCount} migration(s) applied, latest {LatestMigration}.",
                        _provider,
                        applied.Count,
                        applied.Count > 0 ? applied[^1] : "none");
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException and not DatabaseSchemaException && attempt < attempts)
                {
                    _logger.LogWarning("Database not reachable yet (attempt {Attempt} of {Attempts}): {Reason}", attempt, attempts, exception.Message);
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                }
            }
        }
        finally
        {
            _initializeLock.Release();
        }
    }

    /// <summary>Synchronous restore for dependency-injection factories (runs once per collection, at first resolution).</summary>
    public void Restore(IPersistentCollection collection) => RestoreAsync(collection).GetAwaiter().GetResult();

    public async Task RestoreAsync(IPersistentCollection collection, CancellationToken cancellationToken = default)
    {
        await EnsureDatabaseReadyAsync(cancellationToken);

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.Entities.AsNoTracking().Where(entity => entity.Kind == collection.Kind).ToListAsync(cancellationToken);

        var items = new List<PersistentItem>(rows.Count);
        foreach (var row in rows)
        {
            var key = new StoreKey(row.Kind, row.Id);
            _persistedHashes[key] = row.PayloadHash;
            try
            {
                items.Add(new PersistentItem(row.Id, row.TenantId, _serializer.Deserialize(row.Payload, collection.EntityType)));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _unreadable[key] = 0;
                _logger.LogError(exception, "Stored {Kind} '{Id}' could not be read and was skipped. The row is kept unchanged in the database.", row.Kind, row.Id);
            }
        }

        collection.ImportItems(items);
        _logger.LogInformation("Restored {Count} {Kind} item(s) from the database.", items.Count, collection.Kind);
    }

    /// <summary>Writes changed aggregates and removes deleted ones. Returns the number of rows written or deleted.</summary>
    public async Task<int> FlushAsync(IEnumerable<IPersistentCollection> collections, CancellationToken cancellationToken = default)
    {
        if (!_databaseReady)
        {
            return 0;
        }

        await _flushLock.WaitAsync(cancellationToken);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var writes = new List<PendingWrite>();
            var deletes = new List<StoreKey>();

            foreach (var collection in collections)
            {
                IReadOnlyCollection<PersistentItem> items;
                try
                {
                    items = collection.ExportItems();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning(exception, "Could not read {Kind} items for saving; retrying on the next cycle.", collection.Kind);
                    continue;
                }

                var present = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in items)
                {
                    present.Add(item.Id);
                    var key = new StoreKey(collection.Kind, item.Id);

                    string payload;
                    try
                    {
                        payload = _serializer.Serialize(item.Entity);
                        _serializationFailures.TryRemove(key, out _);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // Usually the object changed while it was being read; it is saved on a later cycle.
                        var failures = _serializationFailures.AddOrUpdate(key, 1, (_, count) => count + 1);
                        if (failures == 1 || failures % 100 == 0)
                        {
                            _logger.LogWarning(exception, "Could not serialize {Kind} '{Id}' ({Failures} attempt(s)); will retry.", key.Kind, key.Id, failures);
                        }

                        continue;
                    }

                    var hash = PersistenceSerializer.Hash(payload);
                    var known = _persistedHashes.TryGetValue(key, out var previousHash);
                    if (known && string.Equals(previousHash, hash, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    writes.Add(new PendingWrite(key, !known, new PersistedEntity
                    {
                        Kind = key.Kind,
                        Id = key.Id,
                        TenantId = item.TenantId,
                        UpdatedAtUtc = now,
                        Payload = payload,
                        PayloadHash = hash
                    }));
                }

                foreach (var key in _persistedHashes.Keys)
                {
                    if (key.Kind == collection.Kind && !present.Contains(key.Id) && !_unreadable.ContainsKey(key))
                    {
                        deletes.Add(key);
                    }
                }
            }

            if (writes.Count == 0 && deletes.Count == 0)
            {
                return 0;
            }

            try
            {
                await SaveBatchAsync(writes, deletes, cancellationToken);
                foreach (var write in writes)
                {
                    _persistedHashes[write.Key] = write.Row.PayloadHash;
                }

                foreach (var key in deletes)
                {
                    _persistedHashes.TryRemove(key, out _);
                }

                return writes.Count + deletes.Count;
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
            {
                // The batch assumed a row existed (or not) and the database disagreed; fall back to row-by-row upserts.
                _logger.LogWarning("Batch save failed ({Reason}); saving row by row.", exception.Message);
                return await SaveRowByRowAsync(writes, deletes, cancellationToken);
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private async Task SaveBatchAsync(List<PendingWrite> writes, List<StoreKey> deletes, CancellationToken cancellationToken)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var write in writes)
        {
            if (write.IsNew)
            {
                db.Entities.Add(write.Row);
            }
            else
            {
                db.Entities.Update(write.Row);
            }
        }

        foreach (var key in deletes)
        {
            db.Entities.Remove(new PersistedEntity { Kind = key.Kind, Id = key.Id });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<int> SaveRowByRowAsync(List<PendingWrite> writes, List<StoreKey> deletes, CancellationToken cancellationToken)
    {
        var saved = 0;
        foreach (var write in writes)
        {
            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
                var existing = await db.Entities.FindAsync(new object[] { write.Key.Kind, write.Key.Id }, cancellationToken);
                if (existing is null)
                {
                    db.Entities.Add(write.Row);
                }
                else
                {
                    existing.TenantId = write.Row.TenantId;
                    existing.UpdatedAtUtc = write.Row.UpdatedAtUtc;
                    existing.Payload = write.Row.Payload;
                    existing.PayloadHash = write.Row.PayloadHash;
                }

                await db.SaveChangesAsync(cancellationToken);
                _persistedHashes[write.Key] = write.Row.PayloadHash;
                saved++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Could not save {Kind} '{Id}'; will retry on the next cycle.", write.Key.Kind, write.Key.Id);
            }
        }

        foreach (var key in deletes)
        {
            try
            {
                await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
                var existing = await db.Entities.FindAsync(new object[] { key.Kind, key.Id }, cancellationToken);
                if (existing is not null)
                {
                    db.Entities.Remove(existing);
                    await db.SaveChangesAsync(cancellationToken);
                }

                _persistedHashes.TryRemove(key, out _);
                saved++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Could not delete {Kind} '{Id}'; will retry on the next cycle.", key.Kind, key.Id);
            }
        }

        return saved;
    }

    /// <summary>Opens a connection to report database health.</summary>
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CanConnectAsync(cancellationToken);
    }

    private readonly record struct StoreKey(string Kind, string Id);

    private sealed record PendingWrite(StoreKey Key, bool IsNew, PersistedEntity Row);
}
