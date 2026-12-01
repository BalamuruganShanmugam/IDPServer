using System.Collections.Concurrent;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>Phase 1 (process-local) package registry, seeded with the system library. Replaceable by a persistent store without Application changes.</summary>
public sealed class InMemorySchemaPackageRepository : ISchemaPackageRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<string, SchemaPackageRecord> _packages = new(StringComparer.Ordinal);

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "schema-package";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(SchemaPackageRecord);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _packages.Select(entry => new BoldIdp.Infrastructure.Persistence.PersistentItem(entry.Key, null, entry.Value)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        // Stored packages (customer edits, imports, archives) replace the seeded copies; new system packages stay seeded.
        foreach (var record in items.Select(item => item.Entity).OfType<SchemaPackageRecord>())
        {
            _packages[record.Package.PackageId.Value] = record;
        }
    }

    private readonly object _addLock = new();

    public InMemorySchemaPackageRepository(ISchemaPackageSource systemLibrary)
    {
        ArgumentNullException.ThrowIfNull(systemLibrary);
        foreach (var package in systemLibrary.GetAll())
        {
            _packages[package.PackageId.Value] = new SchemaPackageRecord(package);
        }
    }

    public Task<IReadOnlyList<SchemaPackageRecord>> ListAsync(bool includeArchived = false, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SchemaPackageRecord>>(_packages.Values.Where(r => includeArchived || !r.IsArchived).ToArray());

    public Task<SchemaPackageRecord?> GetAsync(PackageId packageId, CancellationToken cancellationToken = default)
    {
        _packages.TryGetValue(packageId.Value, out var record);
        return Task.FromResult(record);
    }

    public Task AddAsync(SchemaPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        // The name check and the insert are one atomic step, so concurrent duplicates can never share a name.
        lock (_addLock)
        {
            if (_packages.Values.Any(r => !r.IsArchived && string.Equals(r.Package.SchemaName, package.SchemaName, StringComparison.OrdinalIgnoreCase)))
                throw new DuplicatePackageNameException(package.SchemaName);
            if (!_packages.TryAdd(package.PackageId.Value, new SchemaPackageRecord(package)))
                throw new InvalidOperationException($"Package '{package.PackageId}' already exists.");
        }
        return Task.CompletedTask;
    }

    public Task<bool> ReplaceAsync(SchemaPackageRecord expected, SchemaPackageRecord replacement, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        if (expected.Package.PackageId != replacement.Package.PackageId)
            throw new ArgumentException("A replacement must keep the package id.", nameof(replacement));
        return Task.FromResult(_packages.TryUpdate(expected.Package.PackageId.Value, replacement, expected));
    }

    public Task<bool> PurgeAsync(PackageId packageId, CancellationToken cancellationToken = default)
    {
        if (!_packages.TryGetValue(packageId.Value, out var record) || !record.IsArchived)
            return Task.FromResult(false);

        return Task.FromResult(_packages.TryRemove(packageId.Value, out _));
    }
}
