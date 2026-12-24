using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.FolderIntake;
using BoldIdp.Domain.SftpIntake;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Rows of one kind on the generic entity table (<c>bold_entities</c>), so no migration is needed.</summary>
internal sealed class IntakeTable<T>
    where T : class
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new EmailSourceTypeJsonConverter(), new JsonStringEnumConverter() }
    };

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;
    private readonly string _kind;

    public IntakeTable(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store, string kind)
    {
        _contexts = contexts;
        _store = store;
        _kind = kind;
    }

    public async Task SaveAsync(string id, Guid? tenantId, T value, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(value, Json);
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await OpenAsync(cancellationToken);
            var row = await db.Entities.FirstOrDefaultAsync(x => x.Kind == _kind && x.Id == id, cancellationToken);
            if (row is null)
            {
                row = new PersistedEntity { Kind = _kind, Id = id, TenantId = tenantId };
                db.Entities.Add(row);
            }

            row.Payload = payload;
            row.PayloadHash = PersistenceSerializer.Hash(payload);
            row.UpdatedAtUtc = DateTimeOffset.UtcNow;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Another instance created or deleted the same row in between; read it again.
            }
        }
    }

    public async Task<T?> GetAsync(string id, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        var payload = await db.Entities.AsNoTracking().Where(x => x.Kind == _kind && x.Id == id).Select(x => x.Payload).FirstOrDefaultAsync(cancellationToken);
        return payload is null ? null : Read(payload);
    }

    public async Task<bool> ExistsAsync(string id, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Entities.AnyAsync(x => x.Kind == _kind && x.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<T>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        var payloads = await db.Entities.AsNoTracking().Where(x => x.Kind == _kind).Select(x => x.Payload).ToListAsync(cancellationToken);
        return payloads.Select(Read).ToArray();
    }

    public async Task<IReadOnlyList<T>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        var payloads = await db.Entities.AsNoTracking().Where(x => x.Kind == _kind && x.TenantId == tenantId).Select(x => x.Payload).ToListAsync(cancellationToken);
        return payloads.Select(Read).ToArray();
    }

    public async Task<bool> DeleteAsync(string id, Guid tenantId, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Entities.Where(x => x.Kind == _kind && x.Id == id && x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task DeleteByPrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.Entities.Where(x => x.Kind == _kind && x.Id.StartsWith(prefix)).ExecuteDeleteAsync(cancellationToken);
    }

    private static T Read(string payload) => JsonSerializer.Deserialize<T>(payload, Json)!;

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}

/// <summary>Email sources, kind <c>email-source</c>. Holds no secrets.</summary>
public sealed class DatabaseEmailSourceRepository : IEmailSourceRepository
{
    private readonly IntakeTable<EmailSourceSnapshot> _table;

    public DatabaseEmailSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) => _table = new(contexts, store, "email-source");

    public Task SaveAsync(EmailSource source, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(source.Id.ToString("D"), source.TenantId, source.ToSnapshot(), cancellationToken);

    public async Task<EmailSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        await _table.GetAsync(sourceId.ToString("D"), cancellationToken) is { } s && s.TenantId == tenantId ? EmailSource.FromSnapshot(s) : null;

    public async Task<IReadOnlyList<EmailSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(tenantId, cancellationToken)).OrderBy(s => s.CreatedOn).Select(EmailSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<EmailSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(EmailSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _table.DeleteAsync(sourceId.ToString("D"), tenantId, cancellationToken);
}

/// <summary>Watched folders, kind <c>folder-source</c>.</summary>
public sealed class DatabaseFolderSourceRepository : IFolderSourceRepository
{
    private readonly IntakeTable<FolderSourceSnapshot> _table;

    public DatabaseFolderSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) => _table = new(contexts, store, "folder-source");

    public Task SaveAsync(FolderSource source, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(source.Id.ToString("D"), source.TenantId, source.ToSnapshot(), cancellationToken);

    public async Task<FolderSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        await _table.GetAsync(sourceId.ToString("D"), cancellationToken) is { } s && s.TenantId == tenantId ? FolderSource.FromSnapshot(s) : null;

    public async Task<IReadOnlyList<FolderSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(tenantId, cancellationToken)).OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<FolderSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(FolderSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _table.DeleteAsync(sourceId.ToString("D"), tenantId, cancellationToken);
}

/// <summary>SFTP sources, kind <c>sftp-source</c>. Credentials are already encrypted in the snapshot.</summary>
public sealed class DatabaseSftpSourceRepository : ISftpSourceRepository
{
    private readonly IntakeTable<SftpSourceSnapshot> _table;

    public DatabaseSftpSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) => _table = new(contexts, store, "sftp-source");

    public Task SaveAsync(SftpSource source, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(source.Id.ToString("D"), source.TenantId, source.ToSnapshot(), cancellationToken);

    public async Task<SftpSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        await _table.GetAsync(sourceId.ToString("D"), cancellationToken) is { } s && s.TenantId == tenantId ? SftpSource.FromSnapshot(s) : null;

    public async Task<IReadOnlyList<SftpSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(tenantId, cancellationToken)).OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<SftpSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(SftpSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _table.DeleteAsync(sourceId.ToString("D"), tenantId, cancellationToken);
}

/// <summary>Files each SFTP source has seen: one row per source, kind <c>sftp-ledger</c>.</summary>
public sealed class DatabaseSftpLedger : ISftpLedger
{
    private readonly IntakeTable<SftpLedgerEntry[]> _table;

    public DatabaseSftpLedger(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) => _table = new(contexts, store, "sftp-ledger");

    public async Task<IReadOnlyList<SftpLedgerEntry>> LoadAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        await _table.GetAsync(sourceId.ToString("D"), cancellationToken) ?? [];

    public Task ReplaceAsync(Guid sourceId, IReadOnlyCollection<SftpLedgerEntry> entries, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(sourceId.ToString("D"), null, entries.ToArray(), cancellationToken);

    public Task DeleteSourceAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        _table.DeleteByPrefixAsync(sourceId.ToString("D"), cancellationToken);
}

/// <summary>Emails handled by "Leave in mailbox" sources, one row each: kind <c>email-import</c>, id <c>{source}|{SHA-256 of the message id}</c>.</summary>
public sealed class DatabaseEmailImportLedger : IEmailImportLedger
{
    private readonly IntakeTable<ImportedEmail> _table;

    public DatabaseEmailImportLedger(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) => _table = new(contexts, store, "email-import");

    public Task<bool> ContainsAsync(Guid sourceId, string messageId, CancellationToken cancellationToken = default) =>
        _table.ExistsAsync(Id(sourceId, messageId), cancellationToken);

    public Task AddAsync(Guid sourceId, string messageId, DateTimeOffset handledOn, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(Id(sourceId, messageId), null, new ImportedEmail(messageId, handledOn), cancellationToken);

    public Task ForgetSourceAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        _table.DeleteByPrefixAsync(sourceId.ToString("D") + "|", cancellationToken);

    // Hashed: a message id can be longer than the id column, and some databases compare ids without regard to case.
    private static string Id(Guid sourceId, string messageId) => $"{sourceId:D}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(messageId)))}";

    public sealed record ImportedEmail(string MessageId, DateTimeOffset HandledOn);
}

/// <summary>
/// Mailbox sign-ins, kind <c>mailbox-connection</c>. The refresh token is encrypted with ASP.NET Core Data Protection;
/// the plain token exists only in memory.
/// </summary>
public sealed class DatabaseMailboxConnectionStore : IMailboxConnectionStore
{
    private const string Purpose = "BoldIdp.EmailIntake.RefreshTokens.v1";

    private readonly IntakeTable<StoredConnection> _table;
    private readonly IDataProtector _protector;

    public DatabaseMailboxConnectionStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store, IDataProtectionProvider protection)
    {
        _table = new(contexts, store, "mailbox-connection");
        _protector = protection.CreateProtector(Purpose);
    }

    /// <summary>Stored shape. <see cref="ProtectedRefreshToken"/> is the encrypted token.</summary>
    public sealed record StoredConnection(Guid Id, Guid TenantId, EmailSourceType Type, string Account, string ProtectedRefreshToken, string Scopes, DateTimeOffset CreatedOn, DateTimeOffset? LastRefreshedOn);

    public Task SaveAsync(MailboxConnection c, CancellationToken cancellationToken = default) =>
        _table.SaveAsync(c.Id.ToString("D"), c.TenantId, new StoredConnection(c.Id, c.TenantId, c.Type, c.Account, _protector.Protect(c.RefreshToken), c.Scopes, c.CreatedOn, c.LastRefreshedOn), cancellationToken);

    public async Task<MailboxConnection?> GetAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default) =>
        await _table.GetAsync(connectionId.ToString("D"), cancellationToken) is { } c && c.TenantId == tenantId ? Unprotect(c) : null;

    public async Task<IReadOnlyList<MailboxConnection>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _table.ListAsync(cancellationToken)).Select(Unprotect).ToArray();

    public Task DeleteAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default) =>
        _table.DeleteAsync(connectionId.ToString("D"), tenantId, cancellationToken);

    /// <summary>A token that can no longer be decrypted (lost key ring) yields an empty token, which fails refresh and asks the user to sign in again.</summary>
    private MailboxConnection Unprotect(StoredConnection c)
    {
        string token;
        try
        {
            token = _protector.Unprotect(c.ProtectedRefreshToken);
        }
        catch (CryptographicException)
        {
            token = string.Empty;
        }

        return new MailboxConnection(c.Id, c.TenantId, c.Type, c.Account, token, c.Scopes, c.CreatedOn, c.LastRefreshedOn);
    }
}

/// <summary>
/// One poll per source across all server instances: kind <c>intake-lock</c>, the holder in the payload and the end of its lease in
/// <c>updated_at_utc</c>. The lease is renewed while the poll runs, so only a crashed server lets it run out.
/// </summary>
public sealed class DatabaseIntakeSourceLock : IEmailSourceLock
{
    private const string Kind = "intake-lock";
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseIntakeSourceLock(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public IDisposable? TryAcquire(Guid sourceId)
    {
        _store.EnsureDatabaseReadyAsync().GetAwaiter().GetResult();
        var id = sourceId.ToString("D");
        var holder = Guid.NewGuid().ToString("D");
        using var db = _contexts.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var until = now.Add(Duration);

        var taken = db.Entities.Where(x => x.Kind == Kind && x.Id == id && x.UpdatedAtUtc <= now)
            .ExecuteUpdate(set => set.SetProperty(x => x.Payload, holder).SetProperty(x => x.UpdatedAtUtc, until));
        if (taken == 0)
        {
            if (db.Entities.Any(x => x.Kind == Kind && x.Id == id))
            {
                return null;
            }

            try
            {
                db.Entities.Add(new PersistedEntity { Kind = Kind, Id = id, UpdatedAtUtc = until, Payload = holder });
                db.SaveChanges();
            }
            catch (DbUpdateException)
            {
                return null; // Another instance took it in the same moment.
            }
        }

        return new Lease(_contexts, id, holder);
    }

    private sealed class Lease : IDisposable
    {
        private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
        private readonly string _id;
        private readonly string _holder;
        private readonly Timer _renew;
        private int _released;

        public Lease(IDbContextFactory<BoldIdpDbContext> contexts, string id, string holder)
        {
            _contexts = contexts;
            _id = id;
            _holder = holder;
            _renew = new Timer(_ => Renew(), null, Duration / 4, Duration / 4);
        }

        private void Renew()
        {
            if (Volatile.Read(ref _released) != 0) return;
            try
            {
                using var db = _contexts.CreateDbContext();
                var until = DateTimeOffset.UtcNow.Add(Duration);
                Mine(db).ExecuteUpdate(set => set.SetProperty(x => x.UpdatedAtUtc, until));
            }
            catch
            {
                // A missed renewal only lets the lease run out earlier; the next tick tries again.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _renew.Dispose();
            try
            {
                using var db = _contexts.CreateDbContext();
                Mine(db).ExecuteDelete();
            }
            catch
            {
                // The database is not reachable: the lease runs out by itself.
            }
        }

        private IQueryable<PersistedEntity> Mine(BoldIdpDbContext db) => db.Entities.Where(x => x.Kind == Kind && x.Id == _id && x.Payload == _holder);
    }
}
