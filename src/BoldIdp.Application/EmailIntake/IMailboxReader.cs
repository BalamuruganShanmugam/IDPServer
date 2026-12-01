namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Reads and updates one mailbox for the email intake. Implementations live in Infrastructure
/// (Microsoft Graph in phase 1). The reader never sends mail.
/// </summary>
public interface IMailboxReader
{
    /// <summary>Signs in, opens the mailbox and the folders, and counts matching emails. Imports nothing.</summary>
    Task<MailboxTestResult> TestAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default);

    /// <summary>Lists the mailbox folders (top level and one level below).</summary>
    Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists emails with attachments in the configured folder received at or after <paramref name="receivedAfterUtc"/>,
    /// oldest first, at most <paramref name="max"/>. Unread only when <see cref="EmailSourceConfig.ReadMode"/> is UnreadOnly.
    /// </summary>
    Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(EmailSourceConfig config, string? credentialPath, DateTimeOffset receivedAfterUtc, int max, CancellationToken cancellationToken = default);

    /// <summary>Downloads the file attachments of one email. Item and link attachments are not returned.</summary>
    Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default);

    Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default);

    Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the email (the provider moves it to Deleted Items).</summary>
    Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default);
}

public sealed record MailboxFolder(string Id, string DisplayName, string Path, int UnreadCount, int TotalCount);

public sealed record MailboxMessage(
    string Id,
    string? InternetMessageId,
    string Subject,
    string FromAddress,
    DateTimeOffset ReceivedAtUtc,
    bool IsRead,
    bool HasAttachments)
{
    /// <summary>Key used to avoid importing the same email twice.</summary>
    public string DedupeKey => string.IsNullOrWhiteSpace(InternetMessageId) ? Id : InternetMessageId!;
}

public sealed record MailboxAttachment(string Id, string Name, string ContentType, long SizeBytes, bool IsInline, byte[] Content);

public sealed record MailboxTestCheck(string Name, bool Passed, string Detail);

/// <summary>
/// Result of a connection test. <see cref="Result"/> is a <c>ConnectionTestResult</c> name
/// (Success, FailedAuth, FailedConnectivity, FailedPermission, FailedUnknown).
/// </summary>
public sealed record MailboxTestResult(
    bool Success,
    string Result,
    string Message,
    IReadOnlyList<MailboxTestCheck> Checks,
    int? MatchingMessages);
