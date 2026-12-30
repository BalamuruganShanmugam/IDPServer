using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Polls one email source and imports its attachments (S-009C §4).</summary>
public sealed class EmailIntakeProcessor
{
    private readonly IEmailSourceRepository _sources;
    private readonly IEmailActivityRepository _activity;
    private readonly IMailboxAccess _access;
    private readonly MailboxConnectorResolver _connectors;
    private readonly IEmailDocumentIngestor _ingestor;
    private readonly IEmailIntakeState _state;
    private readonly IEmailImportLedger _ledger;
    private readonly TimeProvider _clock;
    private readonly ILogger<EmailIntakeProcessor> _logger;

    public EmailIntakeProcessor(
        IEmailSourceRepository sources,
        IEmailActivityRepository activity,
        IMailboxAccess access,
        MailboxConnectorResolver connectors,
        IEmailDocumentIngestor ingestor,
        IEmailIntakeState state,
        TimeProvider clock,
        ILogger<EmailIntakeProcessor> logger,
        IEmailImportLedger? ledger = null)
    {
        _ledger = ledger ?? new InMemoryEmailImportLedger();
        _sources = sources;
        _activity = activity;
        _access = access;
        _connectors = connectors;
        _ingestor = ingestor;
        _state = state;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Runs one poll. Connection problems set NeedsAttention instead of throwing.</summary>
    public async Task RunAsync(EmailSource source, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        source.RecordCheck(now);
        string? unreachable = null;
        _logger.LogInformation("Email source {SourceId} ({Type}): check started.", source.Id, source.Type);
        try
        {
            var credential = await _access.GetCredentialAsync(source, cancellationToken);
            var connector = _connectors.Get(source.Type);
            var messages = await connector.GetMessagesAsync(credential, source.MailboxToOpen, source.Folder, source.OnlyUnread, cancellationToken);
            foreach (var message in messages.OrderBy(m => m.ReceivedOn))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source.OnlyUnread && message.IsRead)
                {
                    continue;
                }

                // Read-only mode cannot mark or move mail: older mail is left alone and each email is imported once.
                if (source.AfterImport == AfterImportAction.LeaveInMailbox
                    && (message.ReceivedOn < source.CreatedOn || await _ledger.ContainsAsync(source.Id, message.Id, cancellationToken)))
                {
                    continue;
                }

                await ProcessMessageAsync(source, connector, credential, message, cancellationToken);
            }

            _logger.LogInformation("Email source {SourceId}: check finished, {Count} email(s) found.", source.Id, messages.Count);
        }
        catch (MailboxAuthenticationException ex)
        {
            await FailConnectionAsync(source, ex.Message, cancellationToken);
            return;
        }
        catch (MailboxAccessException ex)
        {
            await FailConnectionAsync(source, ex.Message, cancellationToken);
            return;
        }
        catch (MailboxTransientException ex)
        {
            // Throttling, an outage or a wrong server name: try again at the next interval, and tell the user when it lasts.
            unreachable = ex.Message;
            _logger.LogWarning("Email source {SourceId}: mailbox temporarily unavailable ({Reason}); will retry.", source.Id, ex.Message);
        }

        var saved = await SaveCheckAsync(source, latest =>
        {
            if (unreachable is null) latest.RecordReachable();
            else latest.RecordUnreachable(unreachable);
        }, cancellationToken);
        if (unreachable is not null && saved?.UnreachableChecks == 1)
        {
            // Once per outage, so a long one does not fill the activity list.
            await LogConnectionFailureAsync(source, $"{unreachable} Will try again at the next check.", cancellationToken);
        }
    }

    /// <summary>
    /// Saves the poll outcome onto the latest stored copy, so an edit, pause or sign-in made while the poll ran is not overwritten.
    /// A connection error or <paramref name="outcome"/> is kept only when the connection did not change in the meantime.
    /// Returns the saved source, or null when it was deleted.
    /// </summary>
    private async Task<EmailSource?> SaveCheckAsync(EmailSource polled, Action<EmailSource>? outcome, CancellationToken cancellationToken)
    {
        var latest = await _sources.GetAsync(polled.TenantId, polled.Id, cancellationToken);
        if (latest is null)
        {
            return null; // deleted while polling
        }

        var sameConnection = latest.ConnectionId == polled.ConnectionId && latest.Account == polled.Account && latest.ImapHost == polled.ImapHost && latest.ImapPort == polled.ImapPort;
        if (!ReferenceEquals(latest, polled))
        {
            latest.RecordCheck(polled.LastCheckedOn ?? _clock.GetUtcNow());
            if (polled.ConnectionError is not null && latest.ConnectionError is null && sameConnection)
            {
                latest.MarkNeedsAttention(polled.ConnectionError, _clock.GetUtcNow());
            }
        }

        if (sameConnection)
        {
            outcome?.Invoke(latest);
        }

        await _sources.SaveAsync(latest, cancellationToken);
        return latest;
    }

    private async Task ProcessMessageAsync(EmailSource source, IMailboxConnector connector, MailboxCredential credential, MailMessage message, CancellationToken cancellationToken)
    {
        if (!EmailIntakeRules.SenderAllowed(message.From, source.AllowedSenders))
        {
            await SkipOnceAsync(source, message, "Sender is not on the allowed list.", cancellationToken);
            return;
        }

        if (!EmailIntakeRules.SubjectAllowed(message.Subject, source.SubjectContains))
        {
            await SkipOnceAsync(source, message, $"Subject does not contain \"{source.SubjectContains}\".", cancellationToken);
            return;
        }

        var importable = new List<(int Index, MailAttachment Attachment)>();
        var skippedNotes = new List<string>();
        for (var i = 0; i < message.Attachments.Count; i++)
        {
            var attachment = message.Attachments[i];
            var isImage = EmailIntakeRules.IsImage(attachment.FileName, attachment.ContentType);
            if (source.IgnoreInlineImages && isImage && (attachment.IsInline || attachment.Content.Length < EmailIntakeRules.SmallImageBytes))
            {
                skippedNotes.Add($"{attachment.FileName} skipped (inline or small image)");
            }
            else if (!EmailIntakeRules.IsSupportedAttachment(attachment.FileName, attachment.ContentType))
            {
                skippedNotes.Add($"{attachment.FileName} skipped (unsupported file type)");
            }
            else
            {
                importable.Add((i, attachment));
            }
        }

        if (importable.Count == 0)
        {
            var reason = message.Attachments.Count == 0 ? "No attachment." : "No PDF, JPG or PNG attachment. " + string.Join("; ", skippedNotes) + ".";
            await SkipOnceAsync(source, message, reason, cancellationToken);
            return;
        }

        var documentIds = new List<Guid>();
        string? failure = null;
        foreach (var (index, attachment) in importable)
        {
            if (_state.IsAttachmentImported(source.Id, message.Id, index))
            {
                continue;
            }

            try
            {
                documentIds.Add(await _ingestor.IngestAsync(source, message, attachment, cancellationToken));
                _state.MarkAttachmentImported(source.Id, message.Id, index);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure = $"{attachment.FileName} could not be imported: {ex.Message}";
                _logger.LogWarning("Email source {SourceId}: attachment {Index} of message {MessageId} failed to import.", source.Id, index, message.Id);
                break;
            }
        }

        var leave = source.AfterImport == AfterImportAction.LeaveInMailbox;
        if (failure is null)
        {
            if (leave)
            {
                await _ledger.AddAsync(source.Id, message.Id, _clock.GetUtcNow(), cancellationToken);
            }
            else
            {
                await connector.ApplyAfterImportAsync(credential, source.MailboxToOpen, source.Folder, message.Id, source.AfterImport, source.ImportedFolder, cancellationToken);
            }

            _state.Forget(source.Id, message.Id);
            var detail = $"{importable.Count} file{(importable.Count == 1 ? string.Empty : "s")} imported. {DescribeAction(source)}."
                + (skippedNotes.Count > 0 ? " " + string.Join("; ", skippedNotes) + "." : string.Empty);
            await LogAsync(source, message, EmailActivityResult.Imported, detail, documentIds, cancellationToken);
            return;
        }

        var attempts = _state.RecordFailure(source.Id, message.Id);
        if (attempts >= source.MaxRetries && leave)
        {
            await _ledger.AddAsync(source.Id, message.Id, _clock.GetUtcNow(), cancellationToken);
            _state.Forget(source.Id, message.Id);
            await LogAsync(source, message, EmailActivityResult.Failed, $"{failure} Tried {attempts} time{(attempts == 1 ? string.Empty : "s")}, left in the mailbox.", documentIds, cancellationToken);
        }
        else if (attempts >= source.MaxRetries)
        {
            await connector.EnsureFolderAsync(credential, source.MailboxToOpen, source.FailedFolder, cancellationToken);
            await connector.MoveAsync(credential, source.MailboxToOpen, source.Folder, message.Id, source.FailedFolder, cancellationToken);
            _state.Forget(source.Id, message.Id);
            await LogAsync(source, message, EmailActivityResult.Failed, $"{failure} Tried {attempts} time{(attempts == 1 ? string.Empty : "s")}, moved to {source.FailedFolder}.", documentIds, cancellationToken);
        }
        else
        {
            await LogAsync(source, message, EmailActivityResult.Failed, $"{failure} Will retry ({attempts} of {source.MaxRetries}).", documentIds, cancellationToken);
        }
    }

    private async Task SkipOnceAsync(EmailSource source, MailMessage message, string reason, CancellationToken cancellationToken)
    {
        if (_state.TryMarkSkipped(source.Id, message.Id))
        {
            await LogAsync(source, message, EmailActivityResult.Skipped, reason, Array.Empty<Guid>(), cancellationToken);
        }
    }

    private async Task FailConnectionAsync(EmailSource source, string reason, CancellationToken cancellationToken)
    {
        source.MarkNeedsAttention(reason, _clock.GetUtcNow());
        await SaveCheckAsync(source, latest => latest.RecordReachable(), cancellationToken);
        await LogConnectionFailureAsync(source, reason, cancellationToken);
        _logger.LogWarning("Email source {SourceId} needs attention: connection failed.", source.Id);
    }

    private Task LogConnectionFailureAsync(EmailSource source, string reason, CancellationToken cancellationToken) =>
        _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, _clock.GetUtcNow(), "—", "—", 0, EmailActivityResult.Failed, reason, Array.Empty<Guid>(), _clock.GetUtcNow()), cancellationToken);

    private Task LogAsync(EmailSource source, MailMessage message, EmailActivityResult result, string detail, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken) =>
        _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, message.ReceivedOn, message.From, message.Subject, message.Attachments.Count, result, detail, documentIds.ToArray(), _clock.GetUtcNow()), cancellationToken);

    private static string DescribeAction(EmailSource source) => source.AfterImport switch
    {
        AfterImportAction.MarkReadAndMove => $"Marked as read and moved to {source.ImportedFolder}",
        AfterImportAction.MarkRead => "Marked as read",
        AfterImportAction.Move => $"Moved to {source.ImportedFolder}",
        AfterImportAction.MoveToDeletedItems => "Moved to Deleted Items",
        AfterImportAction.MarkReadAndArchive => "Marked as read and archived",
        AfterImportAction.Archive => "Archived",
        AfterImportAction.MoveToTrash => "Moved to Trash",
        AfterImportAction.LeaveInMailbox => "Left in the mailbox",
        _ => source.AfterImport.ToString()
    };
}

public sealed class EmailIntakeOptions
{
    public const string SectionName = "EmailIntake";


    /// <summary>How often the scheduler looks for due sources.</summary>
    public int TickSeconds { get; set; } = 30;

    /// <summary>Enables POST /email-sources/{id}/simulated-messages. Development only, Fake mode only.</summary>
    public bool AllowSimulatedMail { get; set; }

    public const string FakeMode = "Fake";
    public const string LiveMode = "Live";

    /// <summary>"Live" (default: real Microsoft 365, Gmail and IMAP sign-in) or "Fake" (simulated mailboxes). Outside development the server always uses Live.</summary>
    public string ConnectorMode { get; set; } = LiveMode;

    public EmailIntakeOAuthOptions OAuth { get; set; } = new();

    public EmailIntakeImapOptions Imap { get; set; } = new();

    public bool IsLive => string.Equals(ConnectorMode, LiveMode, StringComparison.OrdinalIgnoreCase);
}

public sealed class EmailIntakeImapOptions
{
    /// <summary>
    /// Allows generic IMAP servers on private networks (10.x, 172.16-31.x, 192.168.x), for self-hosted Dovecot or hMailServer.
    /// Loopback and link-local addresses are always refused. Off by default so the Test connection action cannot probe the internal network.
    /// </summary>
    public bool AllowPrivateHosts { get; set; }
}

public sealed class EmailIntakeOAuthOptions
{
    /// <summary>Base of the redirect URI. Set from App:PublicUrl by <see cref="PublicUrlDefaults"/>.</summary>
    public string? RedirectBaseUrl { get; set; }

    public OAuthClientOptions Microsoft { get; set; } = new() { Tenant = "organizations" };

    public OAuthClientOptions Google { get; set; } = new();
}

/// <summary>Client id and secret come from user-secrets or the environment, never from appsettings in source control.</summary>
public sealed class OAuthClientOptions
{
    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    /// <summary>Microsoft only: "organizations" (work accounts), "common" or a tenant id.</summary>
    public string? Tenant { get; set; }

    /// <summary>
    /// Microsoft only, for testing where an organisation grants just Mail.Read: sign-in asks for read-only mail access,
    /// emails stay in the mailbox ("Leave in mailbox") and only the signed-in user's own mailbox can be watched.
    /// </summary>
    public bool ReadOnly { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>Finds due sources and polls each one once, one poll per source at a time (S-009C §4.1, §4.2).</summary>
public sealed class EmailIntakeScheduler
{
    /// <summary>Sign-ins started in the dialog but never saved to a source are removed after this long.</summary>
    public static readonly TimeSpan OrphanConnectionAge = TimeSpan.FromDays(1);

    private readonly IEmailSourceRepository _sources;
    private readonly IEmailSourceLock _lock;
    private readonly EmailIntakeProcessor _processor;
    private readonly IMailboxConnectionStore _connections;
    private readonly IMailboxAccess _access;
    private readonly TimeProvider _clock;
    private readonly ILogger<EmailIntakeScheduler> _logger;

    public EmailIntakeScheduler(IEmailSourceRepository sources, IEmailSourceLock sourceLock, EmailIntakeProcessor processor, IMailboxConnectionStore connections, IMailboxAccess access, TimeProvider clock, ILogger<EmailIntakeScheduler> logger)
    {
        _sources = sources;
        _lock = sourceLock;
        _processor = processor;
        _connections = connections;
        _access = access;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Revokes connections that no source uses and that are older than <see cref="OrphanConnectionAge"/>.</summary>
    public async Task<int> RemoveOrphanConnectionsAsync(CancellationToken cancellationToken = default)
    {
        var used = (await _sources.ListAllAsync(cancellationToken)).Where(s => s.ConnectionId is not null).Select(s => s.ConnectionId!.Value).ToHashSet();
        var cutoff = _clock.GetUtcNow() - OrphanConnectionAge;
        var removed = 0;
        foreach (var connection in await _connections.ListAllAsync(cancellationToken))
        {
            if (!used.Contains(connection.Id) && connection.CreatedOn < cutoff)
            {
                await _access.ReleaseAsync(connection.TenantId, connection.Id, cancellationToken);
                await _connections.DeleteAsync(connection.TenantId, connection.Id, cancellationToken);
                removed++;
            }
        }

        if (removed > 0)
        {
            _logger.LogInformation("Removed {Count} unused mailbox sign-in(s).", removed);
        }

        return removed;
    }

    /// <summary>Returns the number of sources polled.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var polled = 0;
        try
        {
            await RemoveOrphanConnectionsAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Cleaning up unused mailbox sign-ins failed; polling continues.");
        }

        foreach (var listed in await _sources.ListAllAsync(cancellationToken))
        {
            var source = listed;
            if (!source.IsDue(now))
            {
                continue;
            }

            using var handle = _lock.TryAcquire(source.Id);
            if (handle is null)
            {
                continue;
            }

            try
            {
                // Read again under the lock: another server may have finished this poll, or the source may have been changed or deleted.
                if (await _sources.GetAsync(source.TenantId, source.Id, cancellationToken) is not { } current || !current.IsDue(now))
                {
                    continue;
                }

                source = current;
                await _processor.RunAsync(source, cancellationToken);
                polled++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Polling email source {SourceId} failed; it runs again at its next interval.", source.Id);
            }
        }

        return polled;
    }
}
