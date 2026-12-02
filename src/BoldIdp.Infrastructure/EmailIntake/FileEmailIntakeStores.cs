using System.Text.Json;
using System.Text.Json.Serialization;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using Microsoft.AspNetCore.DataProtection;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// A JSON file holding a list of records, loaded once and rewritten atomically (temp file + replace) on every change.
/// Phase 1 storage for email intake (S-009C v1.1 §4); replace with a database behind the same interfaces later.
/// </summary>
internal sealed class JsonFileList<T>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new BoldIdp.Domain.EmailIntake.EmailSourceTypeJsonConverter(), new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<T>? _items;

    public JsonFileList(string path) => _path = path;

    public async Task<IReadOnlyList<T>> ReadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await LoadAsync(cancellationToken)).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Applies <paramref name="change"/> to the list and saves it. Returns what <paramref name="change"/> returns.</summary>
    public async Task<TResult> UpdateAsync<TResult>(Func<List<T>, TResult> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var items = await LoadAsync(cancellationToken);
            var result = change(items);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, items, Json, cancellationToken);
            }

            File.Move(temp, _path, overwrite: true);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<T>> LoadAsync(CancellationToken cancellationToken)
    {
        if (_items is not null)
        {
            return _items;
        }

        if (!File.Exists(_path))
        {
            return _items = new List<T>();
        }

        await using var stream = File.OpenRead(_path);
        _items = await JsonSerializer.DeserializeAsync<List<T>>(stream, Json, cancellationToken) ?? new List<T>();
        return _items;
    }
}

/// <summary>Email sources saved in <c>{storage}/sources.json</c>. Holds no secrets.</summary>
public sealed class FileEmailSourceRepository : IEmailSourceRepository
{
    private readonly JsonFileList<EmailSourceSnapshot> _file;

    public FileEmailSourceRepository(EmailIntakeStoragePaths paths) => _file = new JsonFileList<EmailSourceSnapshot>(Path.Combine(paths.Root, "sources.json"));

    public Task SaveAsync(EmailSource source, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items =>
        {
            items.RemoveAll(s => s.Id == source.Id);
            items.Add(source.ToSnapshot());
            return true;
        }, cancellationToken);

    public async Task<EmailSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var snapshot = (await _file.ReadAsync(cancellationToken)).FirstOrDefault(s => s.Id == sourceId && s.TenantId == tenantId);
        return snapshot is null ? null : EmailSource.FromSnapshot(snapshot);
    }

    public async Task<IReadOnlyList<EmailSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(EmailSource.FromSnapshot).ToArray();

    public async Task<IReadOnlyList<EmailSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).OrderBy(s => s.CreatedOn).Select(EmailSource.FromSnapshot).ToArray();

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items => items.RemoveAll(s => s.Id == sourceId && s.TenantId == tenantId) > 0, cancellationToken);
}

/// <summary>Emails handled by "Leave in mailbox" sources, saved in <c>{storage}/imported-emails.json</c> so a restart never imports them again.</summary>
public sealed class FileEmailImportLedger : IEmailImportLedger
{
    private readonly JsonFileList<ImportedEmail> _file;

    public FileEmailImportLedger(EmailIntakeStoragePaths paths) => _file = new JsonFileList<ImportedEmail>(Path.Combine(paths.Root, "imported-emails.json"));

    public async Task<bool> ContainsAsync(Guid sourceId, string messageId, CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).Any(e => e.SourceId == sourceId && e.MessageId == messageId);

    public Task AddAsync(Guid sourceId, string messageId, DateTimeOffset handledOn, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items =>
        {
            if (!items.Any(e => e.SourceId == sourceId && e.MessageId == messageId))
            {
                items.Add(new ImportedEmail(sourceId, messageId, handledOn));
            }

            return true;
        }, cancellationToken);

    public Task ForgetSourceAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items => items.RemoveAll(e => e.SourceId == sourceId), cancellationToken);

    public sealed record ImportedEmail(Guid SourceId, string MessageId, DateTimeOffset HandledOn);
}

/// <summary>
/// Mailbox connections saved in <c>{storage}/connections.json</c>. The refresh token is encrypted with ASP.NET Core Data Protection;
/// the plain token exists only in memory.
/// </summary>
public sealed class FileMailboxConnectionStore : IMailboxConnectionStore
{
    private const string Purpose = "BoldIdp.EmailIntake.RefreshTokens.v1";

    private readonly JsonFileList<StoredConnection> _file;
    private readonly IDataProtector _protector;

    public FileMailboxConnectionStore(EmailIntakeStoragePaths paths, IDataProtectionProvider protection)
    {
        _file = new JsonFileList<StoredConnection>(Path.Combine(paths.Root, "connections.json"));
        _protector = protection.CreateProtector(Purpose);
    }

    /// <summary>On-disk shape. <see cref="ProtectedRefreshToken"/> is the encrypted token.</summary>
    public sealed record StoredConnection(Guid Id, Guid TenantId, EmailSourceType Type, string Account, string ProtectedRefreshToken, string Scopes, DateTimeOffset CreatedOn, DateTimeOffset? LastRefreshedOn);

    public Task SaveAsync(MailboxConnection connection, CancellationToken cancellationToken = default)
    {
        var stored = new StoredConnection(connection.Id, connection.TenantId, connection.Type, connection.Account, _protector.Protect(connection.RefreshToken), connection.Scopes, connection.CreatedOn, connection.LastRefreshedOn);
        return _file.UpdateAsync(items =>
        {
            items.RemoveAll(c => c.Id == connection.Id);
            items.Add(stored);
            return true;
        }, cancellationToken);
    }

    public async Task<MailboxConnection?> GetAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        var stored = (await _file.ReadAsync(cancellationToken)).FirstOrDefault(c => c.Id == connectionId && c.TenantId == tenantId);
        return stored is null ? null : Unprotect(stored);
    }

    public async Task<IReadOnlyList<MailboxConnection>> ListAllAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken)).Select(Unprotect).OfType<MailboxConnection>().ToArray();

    public Task DeleteAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default) =>
        _file.UpdateAsync(items => items.RemoveAll(c => c.Id == connectionId && c.TenantId == tenantId), cancellationToken);

    /// <summary>A token that can no longer be decrypted (lost key ring) yields an empty token, which fails refresh and asks the user to sign in again.</summary>
    private MailboxConnection Unprotect(StoredConnection c)
    {
        string token;
        try
        {
            token = _protector.Unprotect(c.ProtectedRefreshToken);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            token = string.Empty;
        }

        return new MailboxConnection(c.Id, c.TenantId, c.Type, c.Account, token, c.Scopes, c.CreatedOn, c.LastRefreshedOn);
    }
}

/// <summary>Resolved storage folder for email intake files and the Data Protection key ring.</summary>
public sealed class EmailIntakeStoragePaths
{
    public EmailIntakeStoragePaths(string root)
    {
        Root = root;
        Keys = Path.Combine(root, "keys");
    }

    public string Root { get; }

    public string Keys { get; }

    public static EmailIntakeStoragePaths From(EmailIntakeOptions options)
    {
        var root = string.IsNullOrWhiteSpace(options.Storage.Path)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "BoldIdp", "email-intake")
            : Environment.ExpandEnvironmentVariables(options.Storage.Path);
        return new EmailIntakeStoragePaths(Path.GetFullPath(root));
    }
}
