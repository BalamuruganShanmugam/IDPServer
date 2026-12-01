using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>Audit data kept when a package is archived (soft delete). The package itself is never removed.</summary>
public sealed record SchemaPackageArchive(DateTimeOffset ArchivedAt, string ArchivedBy, string? Reason);

/// <summary>A registered package plus its archive state. <see cref="Archive"/> is null while the package is active.</summary>
public sealed record SchemaPackageRecord(SchemaPackage Package, SchemaPackageArchive? Archive = null)
{
    public bool IsArchived => Archive is not null;
}

/// <summary>Thrown by <see cref="ISchemaPackageRepository.AddAsync"/> when another active package already has the same schema name (case-insensitive).</summary>
public sealed class DuplicatePackageNameException(string name) : InvalidOperationException($"A package named '{name}' already exists.");

/// <summary>Package registry: the read/write store behind the schema administration APIs (FR-7C). Distinct from the read-only <see cref="ISchemaPackageSource"/> system library. Packages are archived, never removed.</summary>
public interface ISchemaPackageRepository
{
    /// <summary>Lists packages. Archived packages are included only when asked for.</summary>
    Task<IReadOnlyList<SchemaPackageRecord>> ListAsync(bool includeArchived = false, CancellationToken cancellationToken = default);

    /// <summary>Gets a package whether or not it is archived; null when unknown.</summary>
    Task<SchemaPackageRecord?> GetAsync(PackageId packageId, CancellationToken cancellationToken = default);

    /// <summary>Adds a package. Throws <see cref="InvalidOperationException"/> when the id already exists and <see cref="DuplicatePackageNameException"/> when an active package already has the name (checked atomically).</summary>
    Task AddAsync(SchemaPackage package, CancellationToken cancellationToken = default);

    /// <summary>
    /// Compare-and-swap: replaces <paramref name="expected"/> only if it is still the stored value. Returns false when the
    /// package changed or disappeared meanwhile, which is how concurrent edits are detected.
    /// </summary>
    Task<bool> ReplaceAsync(SchemaPackageRecord expected, SchemaPackageRecord replacement, CancellationToken cancellationToken = default);

    /// <summary>Permanently removes an archived package. Returns false when the package is missing or not archived.</summary>
    Task<bool> PurgeAsync(PackageId packageId, CancellationToken cancellationToken = default);
}
