namespace BoldIdp.Application.EmailIntake;

public enum EmailDecision
{
    Accept = 0,
    SenderBlocked = 1,
    SenderNotAllowed = 2,
    SubjectNotMatched = 3,
}

public enum AttachmentDecision
{
    Accept = 0,
    SkipInlineImage = 1,
    SkipFileType = 2,
    SkipTooLarge = 3,
    SkipEmpty = 4,
}

/// <summary>
/// Pure rules that decide which emails and attachments are imported. No I/O.
/// </summary>
public static class EmailIntakeFilter
{
    public static EmailDecision EvaluateEmail(EmailSourceConfig config, MailboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);

        var sender = (message.FromAddress ?? string.Empty).Trim();

        if (config.BlockedSenders.Any(rule => SenderMatches(rule, sender)))
        {
            return EmailDecision.SenderBlocked;
        }

        var allowRules = config.AllowedSenders.Where(rule => !string.IsNullOrWhiteSpace(rule)).ToArray();
        if (allowRules.Length > 0 && !allowRules.Any(rule => SenderMatches(rule, sender)))
        {
            return EmailDecision.SenderNotAllowed;
        }

        var keywords = config.SubjectKeywords.Where(keyword => !string.IsNullOrWhiteSpace(keyword)).ToArray();
        if (keywords.Length > 0)
        {
            var subject = message.Subject ?? string.Empty;
            if (!keywords.Any(keyword => subject.Contains(keyword.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return EmailDecision.SubjectNotMatched;
            }
        }

        return EmailDecision.Accept;
    }

    public static AttachmentDecision EvaluateAttachment(EmailSourceConfig config, MailboxAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(attachment);

        var size = attachment.SizeBytes > 0 ? attachment.SizeBytes : attachment.Content?.LongLength ?? 0;
        if (size <= 0)
        {
            return AttachmentDecision.SkipEmpty;
        }

        var extension = EmailSourceConfig.NormalizeExtension(Path.GetExtension(attachment.Name ?? string.Empty));

        if (config.SkipInlineImagesUnderKb > 0 && attachment.IsInline && IsImage(extension, attachment.ContentType) &&
            size < config.SkipInlineImagesUnderKb * 1024L)
        {
            return AttachmentDecision.SkipInlineImage;
        }

        if (extension.Length == 0 || !config.FileTypes.Any(type => string.Equals(EmailSourceConfig.NormalizeExtension(type), extension, StringComparison.OrdinalIgnoreCase)))
        {
            return AttachmentDecision.SkipFileType;
        }

        if (size > config.MaxFileSizeMb * 1024L * 1024L)
        {
            return AttachmentDecision.SkipTooLarge;
        }

        return AttachmentDecision.Accept;
    }

    /// <summary>
    /// A rule is a full address ("billing@vendor.com") or a domain ("@vendor.com" or "vendor.com").
    /// A domain rule also matches subdomains ("eu.vendor.com").
    /// </summary>
    public static bool SenderMatches(string? rule, string? sender)
    {
        if (string.IsNullOrWhiteSpace(rule) || string.IsNullOrWhiteSpace(sender))
        {
            return false;
        }

        var normalizedRule = rule.Trim().ToLowerInvariant();
        var normalizedSender = sender.Trim().ToLowerInvariant();

        if (normalizedRule.Contains('@') && !normalizedRule.StartsWith('@'))
        {
            return normalizedRule == normalizedSender;
        }

        var domain = normalizedRule.TrimStart('@');
        var at = normalizedSender.LastIndexOf('@');
        if (at < 0 || domain.Length == 0)
        {
            return false;
        }

        var senderDomain = normalizedSender[(at + 1)..];
        return senderDomain == domain || senderDomain.EndsWith("." + domain, StringComparison.Ordinal);
    }

    /// <summary>
    /// Content type accepted by document upload for a file extension, or null when the extension is not supported.
    /// Email clients often send application/octet-stream, so the extension decides.
    /// </summary>
    public static string? ContentTypeFor(string fileName) => EmailSourceConfig.NormalizeExtension(Path.GetExtension(fileName ?? string.Empty)) switch
    {
        "pdf" => "application/pdf",
        "png" => "image/png",
        "jpg" or "jpeg" => "image/jpeg",
        "tif" or "tiff" => "image/tiff",
        "doc" => "application/msword",
        "docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => null,
    };

    public static string Describe(EmailDecision decision) => decision switch
    {
        EmailDecision.SenderBlocked => "Skipped: sender blocked",
        EmailDecision.SenderNotAllowed => "Skipped: sender not in allowed list",
        EmailDecision.SubjectNotMatched => "Skipped: subject did not match",
        _ => "Accepted",
    };

    public static string Describe(AttachmentDecision decision) => decision switch
    {
        AttachmentDecision.SkipInlineImage => "inline image skipped",
        AttachmentDecision.SkipFileType => "file type not imported",
        AttachmentDecision.SkipTooLarge => "file too large",
        AttachmentDecision.SkipEmpty => "empty file",
        _ => "accepted",
    };

    private static bool IsImage(string extension, string? contentType) =>
        (contentType ?? string.Empty).StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
        extension is "png" or "jpg" or "jpeg" or "gif" or "bmp" or "tif" or "tiff";
}
