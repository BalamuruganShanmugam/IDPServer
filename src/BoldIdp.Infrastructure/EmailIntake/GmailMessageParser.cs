using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using BoldIdp.Application.EmailIntake;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// The parts of a Gmail API message the intake needs, independent of the Google client library
/// so the parsing rules can be unit-tested. <see cref="GmailMailboxReader"/> maps the API objects into these.
/// </summary>
public sealed record GmailPart(
    string? MimeType,
    string? Filename,
    IReadOnlyDictionary<string, string> Headers,
    string? AttachmentId,
    long Size,
    string? Data,
    IReadOnlyList<GmailPart> Parts);

public sealed record GmailMessageData(
    string Id,
    IReadOnlyList<string> LabelIds,
    long? InternalDateMs,
    GmailPart? Payload);

/// <summary>An attachment found in a Gmail message, before its content is downloaded.</summary>
public sealed record GmailAttachmentRef(string AttachmentId, string FileName, string ContentType, long Size, bool IsInline, string? InlineData);

/// <summary>
/// Pure rules for reading Gmail messages: headers, sender address, received time, attachment parts,
/// base64url decoding and the label changes for each after-import action.
/// </summary>
public static class GmailMessageParser
{
    public const string UnreadLabel = "UNREAD";
    public const string InboxLabel = "INBOX";

    /// <summary>System labels that make no sense as a folder to read or move to.</summary>
    private static readonly HashSet<string> HiddenSystemLabels = new(StringComparer.Ordinal)
    {
        "SENT", "DRAFT", "SPAM", "TRASH", "CHAT", "STARRED", "IMPORTANT", "UNREAD",
    };

    public static MailboxMessage ToMailboxMessage(GmailMessageData message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var headers = message.Payload?.Headers ?? new Dictionary<string, string>();

        return new MailboxMessage(
            message.Id,
            Header(headers, "Message-ID") ?? Header(headers, "Message-Id"),
            Header(headers, "Subject") ?? string.Empty,
            ParseAddress(Header(headers, "From")),
            ReceivedAt(message),
            !message.LabelIds.Contains(UnreadLabel, StringComparer.Ordinal),
            FindAttachments(message.Payload).Count > 0);
    }

    /// <summary>
    /// Every part with a file name and either an attachment id or inline data, depth first.
    /// A part is inline when it has a Content-ID or a Content-Disposition of inline.
    /// </summary>
    public static IReadOnlyList<GmailAttachmentRef> FindAttachments(GmailPart? payload)
    {
        var result = new List<GmailAttachmentRef>();
        if (payload is not null)
        {
            Walk(payload, result);
        }

        return result;
    }

    private static void Walk(GmailPart part, List<GmailAttachmentRef> result)
    {
        if (!string.IsNullOrWhiteSpace(part.Filename) &&
            (!string.IsNullOrWhiteSpace(part.AttachmentId) || !string.IsNullOrWhiteSpace(part.Data)))
        {
            var disposition = Header(part.Headers, "Content-Disposition") ?? string.Empty;
            var inline = Header(part.Headers, "Content-ID") is not null ||
                         disposition.TrimStart().StartsWith("inline", StringComparison.OrdinalIgnoreCase);

            result.Add(new GmailAttachmentRef(
                part.AttachmentId ?? string.Empty,
                Path.GetFileName(part.Filename),
                string.IsNullOrWhiteSpace(part.MimeType) ? "application/octet-stream" : part.MimeType!,
                part.Size,
                inline,
                part.Data));
        }

        foreach (var child in part.Parts)
        {
            Walk(child, result);
        }
    }

    /// <summary>Received time from Gmail's internalDate (ms since epoch), else the Date header.</summary>
    public static DateTimeOffset ReceivedAt(GmailMessageData message)
    {
        if (message.InternalDateMs is > 0)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(message.InternalDateMs.Value);
        }

        var date = message.Payload is null ? null : Header(message.Payload.Headers, "Date");
        if (DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        // Some senders write a wrong weekday ("Tue, 18 Nov ..."); parse again without it.
        var comma = date?.IndexOf(',') ?? -1;
        return comma > 0 && DateTimeOffset.TryParse(date![(comma + 1)..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
            ? parsed.ToUniversalTime()
            : DateTimeOffset.MinValue;
    }

    /// <summary>"Name &lt;ap@vendor.com&gt;" → "ap@vendor.com". Returns the raw value when it cannot be parsed.</summary>
    public static string ParseAddress(string? from)
    {
        if (string.IsNullOrWhiteSpace(from))
        {
            return string.Empty;
        }

        try
        {
            return new MailAddress(from.Trim()).Address;
        }
        catch (FormatException)
        {
            var start = from.LastIndexOf('<');
            var end = from.LastIndexOf('>');
            return start >= 0 && end > start ? from[(start + 1)..end].Trim() : from.Trim();
        }
    }

    /// <summary>Gmail search query for new mail with attachments received at or after <paramref name="receivedAfterUtc"/>.</summary>
    public static string BuildQuery(DateTimeOffset receivedAfterUtc, bool unreadOnly)
    {
        var seconds = Math.Max(0, receivedAfterUtc.ToUnixTimeSeconds());
        var query = $"has:attachment after:{seconds.ToString(CultureInfo.InvariantCulture)}";
        return unreadOnly ? query + " is:unread" : query;
    }

    /// <summary>Labels to add and remove so the message leaves the label being read and lands in the target label.</summary>
    public static (IReadOnlyList<string> Add, IReadOnlyList<string> Remove) MoveChanges(string sourceLabelId, string targetLabelId)
    {
        var remove = new List<string> { UnreadLabel };
        if (!string.IsNullOrWhiteSpace(sourceLabelId) && !string.Equals(sourceLabelId, targetLabelId, StringComparison.Ordinal))
        {
            remove.Add(sourceLabelId);
        }

        return (new[] { targetLabelId }, remove);
    }

    /// <summary>Labels offered as folders: INBOX first, then user labels by name. Other system labels are hidden.</summary>
    public static IReadOnlyList<MailboxFolder> ToFolders(IEnumerable<(string Id, string Name, string Type)> labels)
    {
        return labels
            .Where(label => !string.IsNullOrWhiteSpace(label.Id))
            .Where(label => !string.Equals(label.Type, "system", StringComparison.OrdinalIgnoreCase) ||
                            (!HiddenSystemLabels.Contains(label.Id) && !label.Id.StartsWith("CATEGORY_", StringComparison.Ordinal)))
            .OrderBy(label => label.Id == InboxLabel ? 0 : 1)
            .ThenBy(label => label.Name, StringComparer.OrdinalIgnoreCase)
            .Select(label => new MailboxFolder(label.Id, label.Name, label.Name, 0, 0))
            .ToArray();
    }

    /// <summary>Decodes Gmail's base64url data (no padding, '-' and '_').</summary>
    public static byte[] DecodeBase64Url(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return [];
        }

        var base64 = data.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        return Convert.FromBase64String(base64);
    }

    /// <summary>Returns the key's client_id when the JSON is a service account key, else null.</summary>
    public static string? ReadServiceAccountClientId(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                !string.Equals(type.GetString(), "service_account", StringComparison.Ordinal))
            {
                return null;
            }

            return root.TryGetProperty("client_id", out var clientId) ? clientId.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Header(IReadOnlyDictionary<string, string> headers, string name)
    {
        foreach (var (key, value) in headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}
