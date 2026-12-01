using System.Collections.Concurrent;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
using BoldIdp.Infrastructure.EmailIntake;
using Microsoft.AspNetCore.DataProtection;

namespace BoldIdp.Infrastructure.SftpIntake;

/// <summary>Encrypts SFTP passwords, private keys and passphrases with ASP.NET Core Data Protection.</summary>
public sealed class DataProtectionSftpSecretProtector : ISftpSecretProtector
{
    private const string Purpose = "BoldIdp.SftpIntake.Secrets.v1";

    private readonly IDataProtector _protector;

    public DataProtectionSftpSecretProtector(IDataProtectionProvider provider) => _protector = provider.CreateProtector(Purpose);

    public string Protect(string secret) => _protector.Protect(secret);

    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}

/// <summary>Keeps snapshots, so a source being polled and one being edited are never the same object.</summary>
public sealed class InMemorySftpSourceRepository : ISftpSourceRepository
{
    private readonly ConcurrentDictionary<Guid, SftpSourceSnapshot> _sources = new();

    public Task SaveAsync(SftpSource source, CancellationToken cancellationToken = default)
    {
        _sources[source.Id] = source.ToSnapshot();
        return Task.CompletedTask;
    }

    public Task<SftpSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId ? SftpSource.FromSnapshot(s) : null);

    public Task<IReadOnlyList<SftpSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SftpSource>>(_sources.Values.Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray());

    public Task<IReadOnlyList<SftpSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SftpSource>>(_sources.Values.OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray());

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId && _sources.TryRemove(sourceId, out _));
}

/// <summary>SFTP sources saved in <c>{storage}/sftp-sources.json</c>, next to the email and folder sources. Credentials are stored encrypted.</summary>
public sealed class FileSftpSourceRepository : ISftpSourceRepository
{
    private readonly JsonFileList<SftpSourceSnapshot> _file;

    public FileSftpSourceRepository(EmailIntakeStoragePaths paths) =>
        _file = new JsonFileList<SftpSourceSnapshot>(Path.Combine(paths.Root, "sftp-sources.json"));

    public Task SaveAsync(SftpSource source, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items =>
        {
            items.RemoveAll(s => s.Id == source.Id);
            items.Add(source.ToSnapshot());
            return true;
        }, cancellationToken);

    public async Task<SftpSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var snapshot = (await _file.ReadAsync(cancellationToken)).FirstOrDefault(s => s.Id == sourceId && s.TenantId == tenantId);
        return snapshot is null ? null : SftpSource.FromSnapshot(snapshot);
    }

    public async Task<IReadOnlyList<SftpSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<SftpSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items => items.RemoveAll(s => s.Id == sourceId && s.TenantId == tenantId) > 0, cancellationToken);
}

public sealed class InMemorySftpLedger : ISftpLedger
{
    private readonly ConcurrentDictionary<Guid, SftpLedgerEntry[]> _entries = new();

    public Task<IReadOnlyList<SftpLedgerEntry>> LoadAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SftpLedgerEntry>>(_entries.TryGetValue(sourceId, out var e) ? e : Array.Empty<SftpLedgerEntry>());

    public Task ReplaceAsync(Guid sourceId, IReadOnlyCollection<SftpLedgerEntry> entries, CancellationToken cancellationToken = default)
    {
        _entries[sourceId] = entries.ToArray();
        return Task.CompletedTask;
    }

    public Task DeleteSourceAsync(Guid sourceId, CancellationToken cancellationToken = default)
    {
        _entries.TryRemove(sourceId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>One JSON file per source in <c>{storage}/sftp-ledger/{sourceId}.json</c>, so a busy source never rewrites the others.</summary>
public sealed class FileSftpLedger : ISftpLedger
{
    private readonly string _folder;
    private readonly ConcurrentDictionary<Guid, JsonFileList<SftpLedgerEntry>> _files = new();

    public FileSftpLedger(EmailIntakeStoragePaths paths) => _folder = Path.Combine(paths.Root, "sftp-ledger");

    public Task<IReadOnlyList<SftpLedgerEntry>> LoadAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        File(sourceId).ReadAsync(cancellationToken);

    public Task ReplaceAsync(Guid sourceId, IReadOnlyCollection<SftpLedgerEntry> entries, CancellationToken cancellationToken = default) =>
        File(sourceId).UpdateAsync(items =>
        {
            items.Clear();
            items.AddRange(entries);
            return true;
        }, cancellationToken);

    public Task DeleteSourceAsync(Guid sourceId, CancellationToken cancellationToken = default)
    {
        _files.TryRemove(sourceId, out _);
        var path = PathFor(sourceId);
        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private JsonFileList<SftpLedgerEntry> File(Guid sourceId) => _files.GetOrAdd(sourceId, id => new JsonFileList<SftpLedgerEntry>(PathFor(id)));

    private string PathFor(Guid sourceId) => Path.Combine(_folder, $"{sourceId:N}.json");
}
