using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Package registry in the database. The system library is copied in once (packages already stored are never overwritten).
/// Duplicate active names are rejected by a unique index, and <see cref="ReplaceAsync"/> is a compare-and-swap on the stored
/// content hash, so both stay correct when several server instances share the database.
/// </summary>
public sealed class DatabaseSchemaPackageRepository : ISchemaPackageRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;
    private readonly ISchemaPackageSource _systemLibrary;
    private readonly SemaphoreSlim _seedLock = new(1, 1);
    private volatile bool _seeded;

    public DatabaseSchemaPackageRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store, ISchemaPackageSource systemLibrary)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
        _systemLibrary = systemLibrary;
    }

    public async Task<IReadOnlyList<SchemaPackageRecord>> ListAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var rows = await db.SchemaPackages.AsNoTracking().Where(x => includeArchived || !x.IsArchived).ToListAsync(cancellationToken);
        return rows.Select(Read).ToArray();
    }

    public async Task<SchemaPackageRecord?> GetAsync(PackageId packageId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var row = await db.SchemaPackages.AsNoTracking().FirstOrDefaultAsync(x => x.PackageId == packageId.Value, cancellationToken);
        return row is null ? null : Read(row);
    }

    public async Task AddAsync(SchemaPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        await using var db = await OpenAsync(cancellationToken);
        var name = package.SchemaName.ToLowerInvariant();
        if (await db.SchemaPackages.AnyAsync(x => x.ActiveName == name, cancellationToken))
        {
            throw new DuplicatePackageNameException(package.SchemaName);
        }

        if (await db.SchemaPackages.AnyAsync(x => x.PackageId == package.PackageId.Value, cancellationToken))
        {
            throw new InvalidOperationException($"Package '{package.PackageId}' already exists.");
        }

        db.SchemaPackages.Add(ToRow(new SchemaPackageRecord(package)));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Lost a race with another instance: the unique index or primary key rejected the insert.
            db.ChangeTracker.Clear();
            if (await db.SchemaPackages.AnyAsync(x => x.ActiveName == name, cancellationToken))
            {
                throw new DuplicatePackageNameException(package.SchemaName);
            }

            throw new InvalidOperationException($"Package '{package.PackageId}' already exists.", exception);
        }
    }

    public async Task<bool> ReplaceAsync(SchemaPackageRecord expected, SchemaPackageRecord replacement, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        if (expected.Package.PackageId != replacement.Package.PackageId)
        {
            throw new ArgumentException("A replacement must keep the package id.", nameof(replacement));
        }

        await using var db = await OpenAsync(cancellationToken);
        var id = expected.Package.PackageId.Value;
        var expectedHash = PersistenceSerializer.Hash(_serializer.Serialize(expected));
        var next = ToRow(replacement);
        try
        {
            var updated = await db.SchemaPackages
                .Where(x => x.PackageId == id && x.PayloadHash == expectedHash)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.SchemaName, next.SchemaName)
                    .SetProperty(x => x.IsArchived, next.IsArchived)
                    .SetProperty(x => x.ActiveName, next.ActiveName)
                    .SetProperty(x => x.Payload, next.Payload)
            .SetProperty(x => x.PayloadVersion, PayloadFormat.Current)
                    .SetProperty(x => x.PayloadHash, next.PayloadHash), cancellationToken);
            return updated > 0;
        }
        catch (DbUpdateException)
        {
            // The new name collides with another active package.
            throw new DuplicatePackageNameException(replacement.Package.SchemaName);
        }
    }

    public async Task<bool> PurgeAsync(PackageId packageId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var deleted = await db.SchemaPackages.Where(x => x.PackageId == packageId.Value && x.IsArchived).ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }

    private SchemaPackageRow ToRow(SchemaPackageRecord record)
    {
        var payload = _serializer.Serialize(record);
        return new SchemaPackageRow
        {
            PackageId = record.Package.PackageId.Value,
            SchemaName = record.Package.SchemaName,
            IsArchived = record.IsArchived,
            ActiveName = record.IsArchived ? null : record.Package.SchemaName.ToLowerInvariant(),
            Payload = payload,
            PayloadHash = PersistenceSerializer.Hash(payload)
        };
    }

    private SchemaPackageRecord Read(SchemaPackageRow row) => (SchemaPackageRecord)_serializer.Deserialize(row.Payload, typeof(SchemaPackageRecord));

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await SeedAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }

    /// <summary>Copies system packages that are not stored yet. Stored packages (customer edits, archives) are never overwritten.</summary>
    private async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (_seeded)
        {
            return;
        }

        await _seedLock.WaitAsync(cancellationToken);
        try
        {
            if (_seeded)
            {
                return;
            }

            await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
            var existing = (await db.SchemaPackages.AsNoTracking().Select(x => x.PackageId).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
            foreach (var package in _systemLibrary.GetAll())
            {
                if (existing.Contains(package.PackageId.Value))
                {
                    continue;
                }

                db.SchemaPackages.Add(ToRow(new SchemaPackageRecord(package)));
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    // Another instance seeded it first.
                    db.ChangeTracker.Clear();
                }
            }

            _seeded = true;
        }
        finally
        {
            _seedLock.Release();
        }
    }
}
