using System.Net.Sockets;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// Mailbox over IMAP (port 993, SSL/TLS) signed in with OAuth 2.0 (SASL XOAUTH2). Same contract as the Graph and Gmail connectors:
/// read the watched folder, then move each imported email to the imported folder or to the trash folder, and move failed emails
/// to the failure folder. Message ids are "{UIDVALIDITY}:{UID}" of the watched folder. Nothing is deleted permanently.
/// </summary>
public abstract class ImapMailboxConnectorBase : IMailboxConnector
{
    /// <summary>Newest messages read per poll; the rest are picked up by the next poll (same as the Graph and Gmail connectors).</summary>
    protected const int MessagesPerPoll = 50;

    private const int TimeoutMilliseconds = 100_000;
    private const string Inbox = "Inbox";

    // Folders that are never offered as the folder to watch.
    private const FolderAttributes HiddenFolders = FolderAttributes.Drafts | FolderAttributes.Sent | FolderAttributes.Junk | FolderAttributes.Trash | FolderAttributes.All | FolderAttributes.Flagged;

    public abstract EmailSourceType Type { get; }

    /// <summary>Trash folder used when the server does not announce SPECIAL-USE folders.</summary>
    protected abstract string TrashFolderName { get; }

    /// <summary>Archive folder used when the server does not announce SPECIAL-USE folders.</summary>
    protected abstract string ArchiveFolderName { get; }

    /// <summary>Added to sign-in failures: what the administrator should check.</summary>
    protected abstract string SignInHint { get; }

    private string Host => EmailIntakeRules.ImapHost(Type);

    public Task<IReadOnlyList<string>> ListFoldersAsync(MailboxCredential credential, string mailbox, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<string>>(credential, "open the mailbox", async client =>
        {
            var names = new List<string> { Inbox };
            foreach (var ns in client.PersonalNamespaces)
            {
                foreach (var folder in await client.GetFoldersAsync(ns, StatusItems.None, false, cancellationToken))
                {
                    if ((folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent | HiddenFolders)) == 0)
                    {
                        names.Add(DisplayPath(client, folder));
                    }
                }
            }

            return names.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n.Equals(Inbox, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }, cancellationToken);

    public Task<IReadOnlyList<MailMessage>> GetMessagesAsync(MailboxCredential credential, string mailbox, string folder, bool onlyUnread, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<MailMessage>>(credential, $"read '{folder}'", async client =>
        {
            var watched = await FolderAsync(client, folder, cancellationToken);
            await watched.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            var uids = await watched.SearchAsync(onlyUnread ? SearchQuery.NotSeen : SearchQuery.All, cancellationToken);
            var newest = uids.OrderByDescending(u => u.Id).Take(MessagesPerPoll).ToList();
            if (newest.Count == 0)
            {
                return Array.Empty<MailMessage>();
            }

            var summaries = await watched.FetchAsync(newest,
                MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure,
                cancellationToken);

            var messages = new List<MailMessage>();
            foreach (var summary in summaries)
            {
                var from = summary.Envelope?.From?.Mailboxes.FirstOrDefault()?.Address ?? string.Empty;
                var received = summary.InternalDate ?? summary.Envelope?.Date ?? DateTimeOffset.UtcNow;
                var isRead = summary.Flags is { } flags && flags.HasFlag(MessageFlags.Seen);

                // Download the message only when its structure shows a named part (or the structure is unknown).
                var hasFiles = summary.Body is null || summary.BodyParts.Any(p => !string.IsNullOrEmpty(p.FileName));
                var attachments = hasFiles ? await AttachmentsAsync(watched, summary.UniqueId, cancellationToken) : Array.Empty<MailAttachment>();
                messages.Add(new MailMessage(MessageId(watched.UidValidity, summary.UniqueId), from, summary.Envelope?.Subject ?? string.Empty, received, isRead, attachments));
            }

            return messages;
        }, cancellationToken);

    public Task ApplyAfterImportAsync(MailboxCredential credential, string mailbox, string folder, string messageId, AfterImportAction action, string? importedFolder, CancellationToken cancellationToken = default)
    {
        if (action is not (AfterImportAction.MarkRead or AfterImportAction.MarkReadAndArchive or AfterImportAction.Archive or AfterImportAction.MoveToTrash))
        {
            throw new MailboxAccessException($"{action} is not an IMAP action.");
        }

        return RunAsync(credential, "update the email", async client =>
        {
            if (action is AfterImportAction.MarkRead or AfterImportAction.MarkReadAndArchive)
            {
                var source = await FolderAsync(client, folder, cancellationToken);
                await source.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
                await source.AddFlagsAsync(ParseMessageId(messageId, source.UidValidity), MessageFlags.Seen, true, cancellationToken);
            }

            if (action != AfterImportAction.MarkRead)
            {
                var target = action == AfterImportAction.MoveToTrash
                    ? await TrashAsync(client, cancellationToken)
                    : await ArchiveAsync(client, cancellationToken);
                await MoveLockedAsync(client, folder, messageId, target, cancellationToken);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>The archive folder: the server's announced one, otherwise <see cref="ArchiveFolderName"/>.</summary>
    private async Task<IMailFolder> ArchiveAsync(ImapClient client, CancellationToken cancellationToken)
    {
        if ((client.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0)
        {
            try
            {
                var archive = client.GetFolder(SpecialFolder.Archive) ?? client.GetFolder(SpecialFolder.All);
                if (archive is not null)
                {
                    return archive;
                }
            }
            catch (NotSupportedException)
            {
            }
        }

        return await client.GetFolderAsync(ArchiveFolderName, cancellationToken);
    }

    public Task MoveAsync(MailboxCredential credential, string mailbox, string fromFolder, string messageId, string toFolder, CancellationToken cancellationToken = default) =>
        RunAsync(credential, "move the email", async client =>
        {
            var target = await FolderAsync(client, toFolder, cancellationToken);
            await MoveLockedAsync(client, fromFolder, messageId, target, cancellationToken);
            return true;
        }, cancellationToken);

    public Task EnsureFolderAsync(MailboxCredential credential, string mailbox, string folder, CancellationToken cancellationToken = default) =>
        RunAsync(credential, $"create the folder '{folder}'", async client =>
        {
            var segments = Segments(folder);
            if (segments.Length == 0)
            {
                throw new MailboxAccessException("No folder name was given.");
            }

            var startsAtInbox = segments[0].Equals(Inbox, StringComparison.OrdinalIgnoreCase);
            var parent = startsAtInbox ? client.Inbox : client.GetFolder(client.PersonalNamespaces[0]);
            foreach (var segment in segments.Skip(startsAtInbox ? 1 : 0))
            {
                IMailFolder next;
                try
                {
                    next = await parent.GetSubfolderAsync(segment, cancellationToken);
                }
                catch (FolderNotFoundException)
                {
                    next = await parent.CreateAsync(segment, true, cancellationToken)
                        ?? throw new MailboxAccessException($"The folder '{folder}' could not be created.");
                }

                parent = next;
            }

            return true;
        }, cancellationToken);

    /// <summary>Connects, signs in with XOAUTH2, runs the action and maps MailKit errors to the mailbox exceptions the processor understands.</summary>
    private async Task<T> RunAsync<T>(MailboxCredential credential, string what, Func<ImapClient, Task<T>> action, CancellationToken cancellationToken)
    {
        using var client = new ImapClient { Timeout = TimeoutMilliseconds };
        try
        {
            await client.ConnectAsync(Host, EmailIntakeRules.ImapPort, SecureSocketOptions.SslOnConnect, cancellationToken);
            await client.AuthenticateAsync(new SaslMechanismOAuth2(credential.Account, credential.AccessToken), cancellationToken);
            var result = await action(client);
            await client.DisconnectAsync(true, cancellationToken);
            return result;
        }
        catch (AuthenticationException)
        {
            throw new MailboxAuthenticationException($"IMAP sign-in was rejected. {SignInHint} If the password changed or access was revoked, sign in again.");
        }
        catch (FolderNotFoundException ex)
        {
            throw new MailboxAccessException($"The folder '{ex.FolderName}' was not found.");
        }
        catch (ImapCommandException ex)
        {
            throw new MailboxAccessException($"Could not {what}: {ex.ResponseText}");
        }
        catch (SslHandshakeException)
        {
            throw new MailboxTransientException($"The secure connection to {Host} failed.");
        }
        catch (Exception ex) when (ex is ImapProtocolException or IOException or SocketException or TimeoutException)
        {
            throw new MailboxTransientException($"{Host} could not be reached while trying to {what}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MailboxTransientException($"{Host} did not answer in time.");
        }
    }

    private static async Task MoveLockedAsync(ImapClient client, string fromFolder, string messageId, IMailFolder target, CancellationToken cancellationToken)
    {
        var source = await FolderAsync(client, fromFolder, cancellationToken);
        if (string.Equals(source.FullName, target.FullName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await source.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
        var uid = ParseMessageId(messageId, source.UidValidity);

        // MOVE when the server supports it; otherwise MailKit copies, flags \Deleted and expunges only this message.
        await source.MoveToAsync(uid, target, cancellationToken);
    }

    private async Task<IMailFolder> TrashAsync(ImapClient client, CancellationToken cancellationToken)
    {
        if ((client.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0)
        {
            try
            {
                var trash = client.GetFolder(SpecialFolder.Trash);
                if (trash is not null)
                {
                    return trash;
                }
            }
            catch (NotSupportedException)
            {
            }
        }

        return await client.GetFolderAsync(TrashFolderName, cancellationToken);
    }

    private static async Task<IReadOnlyList<MailAttachment>> AttachmentsAsync(IMailFolder folder, UniqueId uid, CancellationToken cancellationToken)
    {
        // GetMessage uses BODY.PEEK, so reading never marks the email as read.
        var message = await folder.GetMessageAsync(uid, cancellationToken);
        var attachments = new List<MailAttachment>();
        foreach (var part in message.BodyParts.OfType<MimePart>())
        {
            // Only named file parts carry documents; attached emails (message/rfc822) are skipped, as with Microsoft 365.
            if (string.IsNullOrEmpty(part.FileName) || part.Content is null)
            {
                continue;
            }

            using var content = new MemoryStream();
            await part.Content.DecodeToAsync(content, cancellationToken);
            var disposition = part.ContentDisposition?.Disposition ?? string.Empty;
            var isInline = disposition.Equals("inline", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(part.ContentId) && !disposition.Equals("attachment", StringComparison.OrdinalIgnoreCase));
            attachments.Add(new MailAttachment(part.FileName, part.ContentType.MimeType, content.ToArray(), isInline));
        }

        return attachments;
    }

    /// <summary>"Inbox", "Inbox/Invoices" or "Processed" to the server folder. Throws <see cref="FolderNotFoundException"/> when missing.</summary>
    private static async Task<IMailFolder> FolderAsync(ImapClient client, string folder, CancellationToken cancellationToken)
    {
        var segments = Segments(folder);
        if (segments.Length == 0)
        {
            throw new MailboxAccessException("No folder name was given.");
        }

        if (segments.Length == 1 && segments[0].Equals(Inbox, StringComparison.OrdinalIgnoreCase))
        {
            return client.Inbox;
        }

        if (segments[0].Equals(Inbox, StringComparison.OrdinalIgnoreCase))
        {
            segments[0] = client.Inbox.FullName;
        }

        return await client.GetFolderAsync(string.Join(Separator(client), segments), cancellationToken);
    }

    /// <summary>Server folder name shown with "/" between levels and "Inbox" for INBOX.</summary>
    private static string DisplayPath(ImapClient client, IMailFolder folder)
    {
        var separator = folder.DirectorySeparator == '\0' ? Separator(client) : folder.DirectorySeparator;
        var segments = folder.FullName.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 0 && segments[0].Equals(client.Inbox.FullName, StringComparison.OrdinalIgnoreCase))
        {
            segments[0] = Inbox;
        }

        return string.Join('/', segments);
    }

    private static char Separator(ImapClient client) =>
        client.PersonalNamespaces.Count > 0 && client.PersonalNamespaces[0].DirectorySeparator != '\0' ? client.PersonalNamespaces[0].DirectorySeparator : '/';

    private static string[] Segments(string folder) => (folder ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string MessageId(uint uidValidity, UniqueId uid) => $"{uidValidity}:{uid.Id}";

    /// <summary>The UID of a message id, checked against the folder's current UIDVALIDITY.</summary>
    public static UniqueId ParseMessageId(string messageId, uint uidValidity)
    {
        var parts = (messageId ?? string.Empty).Split(':');
        if (parts.Length != 2 || !uint.TryParse(parts[0], out var validity) || !uint.TryParse(parts[1], out var id) || id == 0)
        {
            throw new MailboxAccessException($"'{messageId}' is not an IMAP message id.");
        }

        if (validity != uidValidity)
        {
            throw new MailboxAccessException("The folder was rebuilt on the mail server, so the email could not be found. It is read again at the next check.");
        }

        return new UniqueId(validity, id);
    }
}

/// <summary>Outlook / Microsoft 365 over IMAP (outlook.office365.com). Deleted emails go to Deleted Items.</summary>
public sealed class ImapOutlookMailboxConnector : ImapMailboxConnectorBase
{
    public override EmailSourceType Type => EmailSourceType.ImapOutlook;

    protected override string TrashFolderName => "Deleted Items";

    protected override string ArchiveFolderName => "Archive";

    protected override string SignInHint => "Check that IMAP is turned on for the mailbox (Exchange admin center > mailbox > Email apps) and that the app has the IMAP.AccessAsUser.All permission.";
}

/// <summary>Gmail over IMAP (imap.gmail.com). Folders are labels; deleted emails go to [Gmail]/Trash.</summary>
public sealed class ImapGmailMailboxConnector : ImapMailboxConnectorBase
{
    public override EmailSourceType Type => EmailSourceType.ImapGmail;

    protected override string TrashFolderName => "[Gmail]/Trash";

    protected override string ArchiveFolderName => "[Gmail]/All Mail";

    protected override string SignInHint => "Check that IMAP access is allowed for the account (Google Workspace admin: Apps > Gmail > End user access) and that the https://mail.google.com/ permission was granted.";
}
