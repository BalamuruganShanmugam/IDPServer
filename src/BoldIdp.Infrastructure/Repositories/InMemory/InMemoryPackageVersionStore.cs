using System.Collections.Concurrent;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>In-process <see cref="IPackageVersionStore"/> (REQ-2) for the in-memory host and tests.</summary>
public sealed class InMemoryPackageVersionStore : IPackageVersionStore
{
    public const int KeepLatest = 3;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<(string Version, SchemaPackage Package)>> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, PackagePin> _pins = new();

    public Task SaveAsync(SchemaPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        lock (_gate)
        {
            var id = package.PackageId.Value;
            if (!_versions.TryGetValue(id, out var list)) _versions[id] = list = [];
            if (list.Any(v => v.Version == package.PackageVersion.Value)) return Task.CompletedTask;
            list.Add((package.PackageVersion.Value, package));
            // Keep pinned versions and the latest three.
            var pinned = _pins.Values.Where(p => string.Equals(p.PackageId, id, StringComparison.OrdinalIgnoreCase)).Select(p => p.Version).ToHashSet();
            var keep = list.Skip(Math.Max(0, list.Count - KeepLatest)).Select(v => v.Version).ToHashSet();
            list.RemoveAll(v => !keep.Contains(v.Version) && !pinned.Contains(v.Version));
        }

        return Task.CompletedTask;
    }

    public Task<SchemaPackage?> GetAsync(string packageId, string version, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_versions.TryGetValue(packageId, out var list) ? list.FirstOrDefault(v => v.Version == version).Package : null);
        }
    }

    public Task PinAsync(Guid reviewId, Guid tenantId, PackagePin pin, CancellationToken cancellationToken = default)
    {
        _pins.TryAdd(reviewId, pin);
        return Task.CompletedTask;
    }

    public Task<PackagePin?> GetPinAsync(Guid reviewId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_pins.TryGetValue(reviewId, out var pin) ? pin : null);

    public Task<int> CountPinsAsync(string packageId, string version, CancellationToken cancellationToken = default) =>
        Task.FromResult(_pins.Values.Count(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase) && p.Version == version));
}
