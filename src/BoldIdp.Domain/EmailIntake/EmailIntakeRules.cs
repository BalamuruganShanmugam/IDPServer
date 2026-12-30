using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoldIdp.Domain.EmailIntake;

/// <summary>Mailbox provider of an email source (S-009C §1).</summary>
[JsonConverter(typeof(EmailSourceTypeJsonConverter))]
public enum EmailSourceType
{
    Microsoft365 = 0,
    Gmail = 1,

    /// <summary>Any mailbox that speaks IMAP (Yahoo, Zoho, Fastmail, Dovecot, hMailServer...). Always SSL/TLS; username and password.</summary>
    Imap = 2
}


/// <summary>Reads legacy ImapOutlook/ImapGmail values as Imap when loading existing stored sources.</summary>
public sealed class EmailSourceTypeJsonConverter : JsonConverter<EmailSourceType>
{
    public override EmailSourceType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var num) && Enum.IsDefined(typeof(EmailSourceType), num))
            return (EmailSourceType)num;
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (string.Equals(text, "ImapOutlook", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "ImapGmail", StringComparison.OrdinalIgnoreCase))
                return EmailSourceType.Imap;
            if (Enum.TryParse<EmailSourceType>(text, ignoreCase: true, out var parsed))
                return parsed;
        }
        throw new JsonException($"Unknown EmailSourceType value.");
    }

    public override void Write(Utf8JsonWriter writer, EmailSourceType value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>What happens to an email after all its attachments are imported (S-009C §3). Nothing is deleted permanently.</summary>
public enum AfterImportAction
{
    MarkReadAndMove = 0,
    MarkRead = 1,
    Move = 2,
    MoveToDeletedItems = 3,
    MarkReadAndArchive = 4,
    Archive = 5,
    MoveToTrash = 6,

    /// <summary>Microsoft 365 read-only testing mode (Mail.Read only): the email is not changed; Bold IDP remembers it was imported.</summary>
    LeaveInMailbox = 7,

    /// <summary>Generic IMAP only: the email is deleted from the mailbox (flagged \Deleted and expunged).</summary>
    Delete = 8
}

public enum EmailSourceStatus
{
    Active = 0,
    Paused = 1,
    NeedsAttention = 2
}

public enum EmailActivityResult
{
    Imported = 0,
    Skipped = 1,
    Failed = 2
}

/// <summary>One field-level validation failure. <see cref="Field"/> uses the API (camelCase) name.</summary>
public sealed record EmailSourceValidationError(string Field, string Message);

public sealed class EmailSourceValidationException : Exception
{
    public EmailSourceValidationException(IReadOnlyList<EmailSourceValidationError> errors)
        : base("The email source is not valid.")
    {
        Errors = errors;
    }

    public IReadOnlyList<EmailSourceValidationError> Errors { get; }
}

/// <summary>Single source of the S-009C rules shared by the aggregate, the services and the tests.</summary>
public static class EmailIntakeRules
{
    public const int MaxNameLength = 100;
    public const int SmallImageBytes = 10 * 1024;

    /// <summary>After this many checks in a row that could not reach the mailbox, the source shows NeedsAttention. It is still checked.</summary>
    public const int AttentionAfterUnreachableChecks = 3;

    public static IReadOnlyList<int> AllowedRetryCounts { get; } = new[] { 1, 3, 5 };

    public static IReadOnlyList<int> AllowedPollIntervalsMinutes { get; } = new[] { 5, 15, 60 };

    private static readonly int[] ImapPollIntervalsMinutes = { 1, 5, 15, 60 };

    /// <summary>Poll intervals the type accepts. Generic IMAP also allows every minute.</summary>
    public static IReadOnlyList<int> PollIntervalsFor(EmailSourceType type) => type == EmailSourceType.Imap ? ImapPollIntervalsMinutes : AllowedPollIntervalsMinutes;

    public static IReadOnlyList<string> SupportedExtensions { get; } = new[] { ".pdf", ".jpg", ".jpeg", ".png" };

    private static readonly AfterImportAction[] Microsoft365Unread = { AfterImportAction.MarkReadAndMove, AfterImportAction.MarkRead, AfterImportAction.Move, AfterImportAction.MoveToDeletedItems };
    private static readonly AfterImportAction[] Microsoft365All = { AfterImportAction.Move, AfterImportAction.MoveToDeletedItems };
    private static readonly AfterImportAction[] GmailUnread = { AfterImportAction.MarkReadAndArchive, AfterImportAction.MarkRead, AfterImportAction.Archive, AfterImportAction.MoveToTrash };
    private static readonly AfterImportAction[] GmailAll = { AfterImportAction.Archive, AfterImportAction.MoveToTrash };
    private static readonly AfterImportAction[] ImapUnread = { AfterImportAction.MarkReadAndMove, AfterImportAction.MarkRead, AfterImportAction.Move, AfterImportAction.Delete };
    private static readonly AfterImportAction[] ImapAll = { AfterImportAction.Move, AfterImportAction.Delete };

    public const int DefaultImapPort = 993;
    public const int MaxImapHostLength = 255;

    /// <summary>True for the generic IMAP source type.</summary>
    public static bool IsImap(EmailSourceType type) => type == EmailSourceType.Imap;

    /// <summary>
    /// True when the host looks like a DNS name or IP address. Only the form is checked here; whether the address may be
    /// contacted (loopback, private, link-local) is decided by the host policy in the application layer.
    /// </summary>
    public static bool IsValidImapHost(string? host)
    {
        var value = (host ?? string.Empty).Trim();
        if (value.Length == 0 || value.Length > MaxImapHostLength)
        {
            return false;
        }

        if (System.Net.IPAddress.TryParse(value, out _))
        {
            return true;
        }

        return value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') && !value.StartsWith('.') && !value.EndsWith('.') && !value.Contains("..");
    }

    /// <summary>After-import actions valid for the type and unread setting, default first (S-009C §3).</summary>
    public static IReadOnlyList<AfterImportAction> AllowedActions(EmailSourceType type, bool onlyUnread) => type switch
    {
        EmailSourceType.Microsoft365 => onlyUnread ? Microsoft365Unread : Microsoft365All,
        EmailSourceType.Gmail => onlyUnread ? GmailUnread : GmailAll,
        EmailSourceType.Imap => onlyUnread ? ImapUnread : ImapAll,
        _ => Array.Empty<AfterImportAction>()
    };

    /// <summary>
    /// True when the action may be saved. <see cref="AfterImportAction.LeaveInMailbox"/> is accepted for Microsoft 365 only;
    /// the application allows it only when read-only access is configured.
    /// </summary>
    public static bool IsAllowedAction(EmailSourceType type, bool onlyUnread, AfterImportAction action) =>
        action == AfterImportAction.LeaveInMailbox ? type == EmailSourceType.Microsoft365 : AllowedActions(type, onlyUnread).Contains(action);

    /// <summary>True when the action moves the email to <c>ImportedFolder</c>.</summary>
    public static bool RequiresImportedFolder(AfterImportAction action) =>
        action is AfterImportAction.MarkReadAndMove or AfterImportAction.Move;

    public static string DefaultFailedFolder(EmailSourceType type) => type == EmailSourceType.Gmail ? "Bold IDP - Failed" : "Failed";

    public static bool IsSupportedAttachment(string fileName, string? contentType)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (SupportedExtensions.Contains(extension))
        {
            return true;
        }

        var type = (contentType ?? string.Empty).ToLowerInvariant();
        return type is "application/pdf" or "image/jpeg" or "image/jpg" or "image/png";
    }

    public static bool IsImage(string fileName, string? contentType)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return extension is ".jpg" or ".jpeg" or ".png" || (contentType ?? string.Empty).StartsWith("image/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sender allow-list match (S-009C §4.5). Empty list accepts everyone.</summary>
    public static bool SenderAllowed(string? from, IReadOnlyCollection<string> allowedSenders)
    {
        if (allowedSenders.Count == 0)
        {
            return true;
        }

        var address = (from ?? string.Empty).Trim();
        if (address.Length == 0)
        {
            return false;
        }

        foreach (var raw in allowedSenders)
        {
            var pattern = raw.Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (pattern.StartsWith("*@", StringComparison.Ordinal) || pattern.StartsWith('@'))
            {
                var domain = pattern[(pattern.IndexOf('@') + 1)..];
                if (address.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(address, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Case-insensitive substring match (S-009C §4.6). Empty filter accepts everything.</summary>
    public static bool SubjectAllowed(string? subject, string? subjectContains) =>
        string.IsNullOrWhiteSpace(subjectContains) || (subject ?? string.Empty).Contains(subjectContains.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Splits a comma separated sender list, dropping blanks and duplicates.</summary>
    public static IReadOnlyList<string> ParseSenders(IEnumerable<string>? senders) =>
        (senders ?? Array.Empty<string>())
            .SelectMany(s => (s ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
