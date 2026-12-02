using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>The package version a review is pinned to (REQ-2, FR-7D.9).</summary>
public sealed record PackagePin(string PackageId, string Version);

/// <summary>
/// REQ-2 (FR-7D.9): immutable snapshots of schema package versions and the version each review is pinned to, as ABBYY keeps every
/// skill version a transaction still uses. A snapshot is kept while any review is pinned to it, plus the three latest versions of
/// its package; older unpinned snapshots are removed when a newer one is saved.
/// </summary>
public interface IPackageVersionStore
{
    /// <summary>Stores the package's current version; saving the same version again changes nothing.</summary>
    Task SaveAsync(SchemaPackage package, CancellationToken cancellationToken = default);

    Task<SchemaPackage?> GetAsync(string packageId, string version, CancellationToken cancellationToken = default);

    /// <summary>Pins a review to a version; the first pin of a review wins and later calls change nothing.</summary>
    Task PinAsync(Guid reviewId, Guid tenantId, PackagePin pin, CancellationToken cancellationToken = default);

    Task<PackagePin?> GetPinAsync(Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>How many reviews are pinned to the version (shown in the package editor).</summary>
    Task<int> CountPinsAsync(string packageId, string version, CancellationToken cancellationToken = default);
}
