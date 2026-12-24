using System.Collections.Concurrent;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Domain.FolderIntake;

namespace BoldIdp.Infrastructure.FolderIntake;

/// <summary>Keeps snapshots, so a folder being scanned and one being edited are never the same object.</summary>
public sealed class InMemoryFolderSourceRepository : IFolderSourceRepository
{
    private readonly ConcurrentDictionary<Guid, FolderSourceSnapshot> _sources = new();

    public Task SaveAsync(FolderSource source, CancellationToken cancellationToken = default)
    {
        _sources[source.Id] = source.ToSnapshot();
        return Task.CompletedTask;
    }

    public Task<FolderSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId ? FolderSource.FromSnapshot(s) : null);

    public Task<IReadOnlyList<FolderSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FolderSource>>(_sources.Values.Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray());

    public Task<IReadOnlyList<FolderSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FolderSource>>(_sources.Values.OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray());

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId && _sources.TryRemove(sourceId, out _));
}
