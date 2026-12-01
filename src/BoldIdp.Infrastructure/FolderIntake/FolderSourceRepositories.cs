using System.Collections.Concurrent;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Domain.FolderIntake;
using BoldIdp.Infrastructure.EmailIntake;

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

/// <summary>Watched folders saved in <c>{storage}/folder-sources.json</c>, next to the email sources.</summary>
public sealed class FileFolderSourceRepository : IFolderSourceRepository
{
    private readonly JsonFileList<FolderSourceSnapshot> _file;

    public FileFolderSourceRepository(EmailIntakeStoragePaths paths) =>
        _file = new JsonFileList<FolderSourceSnapshot>(Path.Combine(paths.Root, "folder-sources.json"));

    public Task SaveAsync(FolderSource source, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items =>
        {
            items.RemoveAll(s => s.Id == source.Id);
            items.Add(source.ToSnapshot());
            return true;
        }, cancellationToken);

    public async Task<FolderSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var snapshot = (await _file.ReadAsync(cancellationToken)).FirstOrDefault(s => s.Id == sourceId && s.TenantId == tenantId);
        return snapshot is null ? null : FolderSource.FromSnapshot(snapshot);
    }

    public async Task<IReadOnlyList<FolderSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<FolderSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items => items.RemoveAll(s => s.Id == sourceId && s.TenantId == tenantId) > 0, cancellationToken);
}
