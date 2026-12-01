using System.Collections.Concurrent;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// In-memory mailboxes behind the fake connectors (S-009C §1). Lets development and tests run the whole intake flow
/// without Microsoft Graph or the Gmail API. Replace with real connectors once OAuth and a secrets store exist.
/// </summary>
public sealed class FakeMailboxStore
{
    private static readonly string[] Microsoft365Folders = { "Inbox", "Inbox/Invoices", "Inbox/Purchase Orders", "Processed", "Failed", "Deleted Items" };
    private static readonly string[] GmailLabels = { "Inbox", "Invoices", "Purchase Orders", "Archive", "Trash" };
    private static readonly string[] ImapOutlookFolders = { "Inbox", "Inbox/Invoices", "Processed", "Failed", "Deleted Items" };
    private static readonly string[] ImapGmailFolders = { "Inbox", "Invoices", "Processed", "Failed", "[Gmail]/All Mail", "[Gmail]/Trash" };

    private readonly ConcurrentDictionary<(EmailSourceType, string), Mailbox> _mailboxes = new();
    private readonly ConcurrentDictionary<string, byte> _revoked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folder or label name to messages. Locked per mailbox.</summary>
    public sealed class Mailbox
    {
        public object Gate { get; } = new();

        public Dictionary<string, List<FakeMessage>> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class FakeMessage
    {
        public required string Id { get; init; }

        public required string From { get; init; }

        public required string Subject { get; init; }

        public required DateTimeOffset ReceivedOn { get; init; }

        public bool IsRead { get; set; }

        public required IReadOnlyList<MailAttachment> Attachments { get; init; }

        public MailMessage ToMessage() => new(Id, From, Subject, ReceivedOn, IsRead, Attachments);
    }

    public Mailbox Get(EmailSourceType type, string mailbox) => _mailboxes.GetOrAdd((type, mailbox.Trim().ToLowerInvariant()), _ =>
    {
        var box = new Mailbox();
        var folders = type switch
        {
            EmailSourceType.Gmail => GmailLabels,
            EmailSourceType.ImapOutlook => ImapOutlookFolders,
            EmailSourceType.ImapGmail => ImapGmailFolders,
            _ => Microsoft365Folders
        };
        foreach (var name in folders)
        {
            box.Folders[name] = new List<FakeMessage>();
        }

        return box;
    });

    /// <summary>Puts a message in a folder and returns its id.</summary>
    public string Deliver(EmailSourceType type, string mailbox, string folder, string from, string subject, IReadOnlyList<MailAttachment> attachments, DateTimeOffset receivedOn, bool isRead = false)
    {
        var box = Get(type, mailbox);
        var message = new FakeMessage { Id = Guid.NewGuid().ToString("N"), From = from, Subject = subject, ReceivedOn = receivedOn, IsRead = isRead, Attachments = attachments };
        lock (box.Gate)
        {
            if (!box.Folders.TryGetValue(folder, out var list))
            {
                list = new List<FakeMessage>();
                box.Folders[folder] = list;
            }

            list.Add(message);
        }

        return message.Id;
    }

    /// <summary>Simulates revoked consent or a changed password for an account.</summary>
    public void Revoke(string account) => _revoked[account.Trim()] = 0;

    public void Restore(string account) => _revoked.TryRemove(account.Trim(), out _);

    public bool IsRevoked(string account) => _revoked.ContainsKey(account.Trim());

    public IReadOnlyList<FakeMessage> Messages(EmailSourceType type, string mailbox, string folder)
    {
        var box = Get(type, mailbox);
        lock (box.Gate)
        {
            return box.Folders.TryGetValue(folder, out var list) ? list.ToArray() : Array.Empty<FakeMessage>();
        }
    }
}

/// <summary>Fake access: accepts any email-shaped account that is not revoked and issues an opaque token. No real mailbox is contacted.</summary>
public sealed class FakeMailboxAccess : IMailboxAccess
{
    private readonly FakeMailboxStore _store;

    public FakeMailboxAccess(FakeMailboxStore store) => _store = store;

    public string Mode => EmailIntakeOptions.FakeMode;

    public Task<MailboxCredential> ResolveAsync(Guid tenantId, EmailSourceType type, string? account, Guid? connectionId, CancellationToken cancellationToken = default)
    {
        var trimmed = (account ?? string.Empty).Trim();
        if (trimmed.Length == 0 || !trimmed.Contains('@'))
        {
            throw new MailboxAuthenticationException("Sign in with a valid account.");
        }

        if (_store.IsRevoked(trimmed))
        {
            throw new MailboxAuthenticationException("Sign-in failed. The account's password changed or consent was revoked.");
        }

        return Task.FromResult(new MailboxCredential(trimmed, "fake-" + Guid.NewGuid().ToString("N")));
    }

    public Task<MailboxCredential> GetCredentialAsync(EmailSource source, CancellationToken cancellationToken = default) =>
        ResolveAsync(source.TenantId, source.Type, source.Account, source.ConnectionId, cancellationToken);

    public Task ReleaseAsync(Guid tenantId, Guid? connectionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Fake connector shared by both types; <see cref="Type"/> selects the folder set and the action semantics.</summary>
public class FakeMailboxConnector : IMailboxConnector
{
    private readonly FakeMailboxStore _store;

    public FakeMailboxConnector(EmailSourceType type, FakeMailboxStore store)
    {
        Type = type;
        _store = store;
    }

    public EmailSourceType Type { get; }

    public Task<IReadOnlyList<string>> ListFoldersAsync(MailboxCredential credential, string mailbox, CancellationToken cancellationToken = default)
    {
        Authorize(credential);
        var box = _store.Get(Type, mailbox);
        lock (box.Gate)
        {
            return Task.FromResult<IReadOnlyList<string>>(box.Folders.Keys.OrderBy(k => k.Equals("Inbox", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray());
        }
    }

    public virtual Task<IReadOnlyList<MailMessage>> GetMessagesAsync(MailboxCredential credential, string mailbox, string folder, bool onlyUnread, CancellationToken cancellationToken = default)
    {
        Authorize(credential);
        var box = _store.Get(Type, mailbox);
        lock (box.Gate)
        {
            if (!box.Folders.TryGetValue(folder, out var list))
            {
                throw new MailboxAccessException($"The {(Type == EmailSourceType.Gmail ? "label" : "folder")} '{folder}' was not found.");
            }

            return Task.FromResult<IReadOnlyList<MailMessage>>(list.Where(m => !onlyUnread || !m.IsRead).Select(m => m.ToMessage()).ToArray());
        }
    }

    public Task ApplyAfterImportAsync(MailboxCredential credential, string mailbox, string folder, string messageId, AfterImportAction action, string? importedFolder, CancellationToken cancellationToken = default)
    {
        Authorize(credential);
        var box = _store.Get(Type, mailbox);
        lock (box.Gate)
        {
            var message = Find(box, folder, messageId);
            switch (action)
            {
                case AfterImportAction.MarkRead:
                    message.IsRead = true;
                    break;
                case AfterImportAction.MarkReadAndMove:
                    message.IsRead = true;
                    MoveLocked(box, folder, message, importedFolder ?? throw new MailboxAccessException("No folder for imported emails."));
                    break;
                case AfterImportAction.Move:
                    MoveLocked(box, folder, message, importedFolder ?? throw new MailboxAccessException("No folder for imported emails."));
                    break;
                case AfterImportAction.MoveToDeletedItems:
                    MoveLocked(box, folder, message, "Deleted Items");
                    break;
                case AfterImportAction.MarkReadAndArchive:
                    message.IsRead = true;
                    MoveLocked(box, folder, message, ArchiveFolder);
                    break;
                case AfterImportAction.Archive:
                    MoveLocked(box, folder, message, ArchiveFolder);
                    break;
                case AfterImportAction.MoveToTrash:
                    MoveLocked(box, folder, message, TrashFolder);
                    break;
                default:
                    throw new MailboxAccessException($"Unsupported action {action}.");
            }
        }

        return Task.CompletedTask;
    }

    public Task MoveAsync(MailboxCredential credential, string mailbox, string fromFolder, string messageId, string toFolder, CancellationToken cancellationToken = default)
    {
        Authorize(credential);
        var box = _store.Get(Type, mailbox);
        lock (box.Gate)
        {
            MoveLocked(box, fromFolder, Find(box, fromFolder, messageId), toFolder);
        }

        return Task.CompletedTask;
    }

    public Task EnsureFolderAsync(MailboxCredential credential, string mailbox, string folder, CancellationToken cancellationToken = default)
    {
        Authorize(credential);
        var box = _store.Get(Type, mailbox);
        lock (box.Gate)
        {
            if (!box.Folders.ContainsKey(folder))
            {
                box.Folders[folder] = new List<FakeMailboxStore.FakeMessage>();
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Where "Move to Trash" / IMAP "Delete" puts the email for this type.</summary>
    private string TrashFolder => Type switch
    {
        EmailSourceType.ImapOutlook => "Deleted Items",
        EmailSourceType.ImapGmail => "[Gmail]/Trash",
        _ => "Trash"
    };

    private string ArchiveFolder => Type == EmailSourceType.ImapGmail ? "[Gmail]/All Mail" : "Archive";

    private void Authorize(MailboxCredential credential)
    {
        if (credential is null || string.IsNullOrWhiteSpace(credential.AccessToken) || _store.IsRevoked(credential.Account))
        {
            throw new MailboxAuthenticationException("Sign-in expired. The account's password changed or consent was revoked.");
        }
    }

    private static FakeMailboxStore.FakeMessage Find(FakeMailboxStore.Mailbox box, string folder, string messageId) =>
        (box.Folders.TryGetValue(folder, out var list) ? list.FirstOrDefault(m => m.Id == messageId) : null)
        ?? throw new MailboxAccessException($"Message '{messageId}' is no longer in '{folder}'.");

    private static void MoveLocked(FakeMailboxStore.Mailbox box, string fromFolder, FakeMailboxStore.FakeMessage message, string toFolder)
    {
        if (string.Equals(fromFolder, toFolder, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!box.Folders.TryGetValue(toFolder, out var target))
        {
            target = new List<FakeMailboxStore.FakeMessage>();
            box.Folders[toFolder] = target;
        }

        box.Folders[fromFolder].Remove(message);
        target.Add(message);
    }
}

public sealed class FakeMicrosoft365Connector : FakeMailboxConnector
{
    public FakeMicrosoft365Connector(FakeMailboxStore store) : base(EmailSourceType.Microsoft365, store) { }
}

public sealed class FakeGmailConnector : FakeMailboxConnector
{
    public FakeGmailConnector(FakeMailboxStore store) : base(EmailSourceType.Gmail, store) { }
}

public sealed class FakeImapOutlookConnector : FakeMailboxConnector
{
    public FakeImapOutlookConnector(FakeMailboxStore store) : base(EmailSourceType.ImapOutlook, store) { }
}

public sealed class FakeImapGmailConnector : FakeMailboxConnector
{
    public FakeImapGmailConnector(FakeMailboxStore store) : base(EmailSourceType.ImapGmail, store) { }
}
