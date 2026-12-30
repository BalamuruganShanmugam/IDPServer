using BoldIdp.Domain.EmailIntake;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Access to a signed-in mailbox. Never logged and never returned by the API (S-009C §6).</summary>
/// <summary>Generic IMAP: <c>AccessToken</c> carries the password, and <c>Host</c> / <c>Port</c> say where to connect (always SSL/TLS).</summary>
public sealed record MailboxCredential(string Account, string AccessToken, string? Host = null, int Port = EmailIntakeRules.DefaultImapPort)
{
    public override string ToString() => $"MailboxCredential({Account})";
}

public sealed record MailAttachment(string FileName, string ContentType, byte[] Content, bool IsInline = false)
{
    public override string ToString() => $"MailAttachment({FileName}, {Content.Length} bytes)";
}

public sealed record MailMessage(string Id, string From, string Subject, DateTimeOffset ReceivedOn, bool IsRead, IReadOnlyList<MailAttachment> Attachments);

/// <summary>Sign-in failed or access was revoked. The source goes to NeedsAttention.</summary>
public sealed class MailboxAuthenticationException : Exception
{
    public MailboxAuthenticationException(string message) : base(message) { }
}

/// <summary>The mailbox or folder could not be read or changed.</summary>
public sealed class MailboxAccessException : Exception
{
    public MailboxAccessException(string message) : base(message) { }
}

/// <summary>Throttling or a temporary provider outage. The poll stops and runs again at the next interval; the source shows NeedsAttention after several such checks in a row.</summary>
public sealed class MailboxTransientException : Exception
{
    public MailboxTransientException(string message) : base(message) { }
}

/// <summary>Mailbox provider contract. One implementation per <see cref="EmailSourceType"/>.</summary>
public interface IMailboxConnector
{
    EmailSourceType Type { get; }

    Task<IReadOnlyList<string>> ListFoldersAsync(MailboxCredential credential, string mailbox, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MailMessage>> GetMessagesAsync(MailboxCredential credential, string mailbox, string folder, bool onlyUnread, CancellationToken cancellationToken = default);

    /// <summary>Runs the after-import action. Moves never delete permanently.</summary>
    Task ApplyAfterImportAsync(MailboxCredential credential, string mailbox, string folder, string messageId, AfterImportAction action, string? importedFolder, CancellationToken cancellationToken = default);

    Task MoveAsync(MailboxCredential credential, string mailbox, string fromFolder, string messageId, string toFolder, CancellationToken cancellationToken = default);

    /// <summary>Creates the folder (Microsoft 365) or label (Gmail) when it does not exist.</summary>
    Task EnsureFolderAsync(MailboxCredential credential, string mailbox, string folder, CancellationToken cancellationToken = default);
}

/// <summary>
/// Gives the processor and the service a usable credential for a mailbox. The fake implementation accepts any account;
/// the live one loads the signed-in <see cref="MailboxConnection"/> and refreshes its access token (S-009C v1.1).
/// </summary>
public interface IMailboxAccess
{
    /// <summary>"Fake" or "Live".</summary>
    string Mode { get; }

    /// <summary>Credential for a mailbox that is being added or tested. Live mode needs <paramref name="connectionId"/>; fake mode needs <paramref name="account"/>.</summary>
    Task<MailboxCredential> ResolveAsync(Guid tenantId, EmailSourceType type, string? account, Guid? connectionId, CancellationToken cancellationToken = default);

    /// <summary>Credential for a saved source. Throws <see cref="MailboxAuthenticationException"/> when sign-in is missing or revoked.</summary>
    Task<MailboxCredential> GetCredentialAsync(EmailSource source, CancellationToken cancellationToken = default);

    /// <summary>Revokes and forgets a connection that is no longer used (source deleted or signed in with another account).</summary>
    Task ReleaseAsync(Guid tenantId, Guid? connectionId, CancellationToken cancellationToken = default);
}

/// <summary>A signed-in Microsoft or Gmail account. <see cref="RefreshToken"/> is a secret: encrypted at rest, never logged or returned.</summary>
public sealed record MailboxConnection(
    Guid Id,
    Guid TenantId,
    EmailSourceType Type,
    string Account,
    string RefreshToken,
    string Scopes,
    DateTimeOffset CreatedOn,
    DateTimeOffset? LastRefreshedOn)
{
    public override string ToString() => $"MailboxConnection({Id}, {Type}, {Account})";
}

public interface IMailboxConnectionStore
{
    Task SaveAsync(MailboxConnection connection, CancellationToken cancellationToken = default);

    Task<MailboxConnection?> GetAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MailboxConnection>> ListAllAsync(CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default);
}

public interface IEmailSourceRepository
{
    Task SaveAsync(EmailSource source, CancellationToken cancellationToken = default);

    Task<EmailSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmailSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Every source of every tenant, for the scheduler.</summary>
    Task<IReadOnlyList<EmailSource>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);
}

public interface IEmailActivityRepository
{
    Task AddAsync(EmailActivity activity, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<(IReadOnlyList<EmailActivity> Items, int Total)> ListAsync(Guid tenantId, Guid? sourceId, int page, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>Emails already handled by a "Leave in mailbox" source, kept across restarts so each email is imported once.</summary>
public interface IEmailImportLedger
{
    Task<bool> ContainsAsync(Guid sourceId, string messageId, CancellationToken cancellationToken = default);

    Task AddAsync(Guid sourceId, string messageId, DateTimeOffset handledOn, CancellationToken cancellationToken = default);

    Task ForgetSourceAsync(Guid sourceId, CancellationToken cancellationToken = default);
}

/// <summary>Ledger for tests and Memory storage. Cleared on restart.</summary>
public sealed class InMemoryEmailImportLedger : IEmailImportLedger
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), DateTimeOffset> _items = new();

    public Task<bool> ContainsAsync(Guid sourceId, string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_items.ContainsKey((sourceId, messageId)));

    public Task AddAsync(Guid sourceId, string messageId, DateTimeOffset handledOn, CancellationToken cancellationToken = default)
    {
        _items[(sourceId, messageId)] = handledOn;
        return Task.CompletedTask;
    }

    public Task ForgetSourceAsync(Guid sourceId, CancellationToken cancellationToken = default)
    {
        foreach (var key in _items.Keys.Where(k => k.Item1 == sourceId).ToArray())
        {
            _items.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }
}

/// <summary>One poll per source at a time (S-009C §4.2).</summary>
public interface IEmailSourceLock
{
    /// <summary>Returns a handle that releases the lock, or null when the source is already being polled.</summary>
    IDisposable? TryAcquire(Guid sourceId);
}

/// <summary>Phase 1 in-memory processing state: retry counts, imported attachments and skip markers (S-009C §4.13).</summary>
public interface IEmailIntakeState
{
    int RecordFailure(Guid sourceId, string messageId);

    bool IsAttachmentImported(Guid sourceId, string messageId, int attachmentIndex);

    void MarkAttachmentImported(Guid sourceId, string messageId, int attachmentIndex);

    /// <summary>True the first time a message is skipped, so the skip is logged once.</summary>
    bool TryMarkSkipped(Guid sourceId, string messageId);

    /// <summary>Drops everything kept for a message once it has left the watched folder.</summary>
    void Forget(Guid sourceId, string messageId);
}

/// <summary>Sends one attachment through the normal upload pipeline.</summary>
public interface IEmailDocumentIngestor
{
    Task<Guid> IngestAsync(EmailSource source, MailMessage message, MailAttachment attachment, CancellationToken cancellationToken = default);
}

public sealed class EmailSourceNotFoundException : Exception
{
    public EmailSourceNotFoundException(Guid id) : base($"Email source '{id}' was not found.") { }
}

/// <summary>Resolves the connector for a source type.</summary>
public sealed class MailboxConnectorResolver
{
    private readonly IReadOnlyDictionary<EmailSourceType, IMailboxConnector> _connectors;

    public MailboxConnectorResolver(IEnumerable<IMailboxConnector> connectors)
    {
        _connectors = connectors.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => g.Last());
    }

    public IMailboxConnector Get(EmailSourceType type) =>
        _connectors.TryGetValue(type, out var connector) ? connector : throw new MailboxAccessException($"No connector is registered for {type}.");
}
