using System.Collections.Concurrent;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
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
