using BoldIdp.Domain.EmailIntake;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Create/update body for an email source (S-009C §5). Enum values are sent as their names.</summary>
public sealed record EmailSourceRequest
{
    public string Name { get; init; } = string.Empty;

    public string Type { get; init; } = nameof(EmailSourceType.Microsoft365);

    /// <summary>Signed-in account. With the fake connector this is the account name; OAuth will replace it with an authorization code.</summary>
    public string Account { get; init; } = string.Empty;

    /// <summary>Live mode: the connection returned by the sign-in popup. The account is then taken from the connection.</summary>
    public Guid? ConnectionId { get; init; }

    public string? MailboxAddress { get; init; }

    public string Folder { get; init; } = "Inbox";

    public IReadOnlyList<string>? AllowedSenders { get; init; }

    public string? SubjectContains { get; init; }

    public bool OnlyUnread { get; init; } = true;

    public bool IgnoreInlineImages { get; init; } = true;

    public string? AfterImport { get; init; }

    public string? ImportedFolder { get; init; }

    public string? FailedFolder { get; init; }

    public int MaxRetries { get; init; } = 3;

    public int PollIntervalMinutes { get; init; } = 5;

    public bool Enabled { get; init; } = true;

    /// <summary>Generic IMAP: server name. The username goes in <see cref="Account"/>.</summary>
    public string? ImapHost { get; init; }

    public int ImapPort { get; init; } = EmailIntakeRules.DefaultImapPort;

    /// <summary>Generic IMAP: write-only. Empty on update keeps the saved password. Never returned by the API.</summary>
    public string? Password { get; init; }

    /// <summary>Generic IMAP: poll as soon as the source is saved.</summary>
    public bool RunImmediately { get; init; } = true;
}

public sealed record EmailSourceDto(
    Guid Id,
    string Name,
    string Type,
    string Account,
    string? MailboxAddress,
    string Folder,
    IReadOnlyList<string> AllowedSenders,
    string? SubjectContains,
    bool OnlyUnread,
    bool IgnoreInlineImages,
    string AfterImport,
    string? ImportedFolder,
    string FailedFolder,
    int MaxRetries,
    int PollIntervalMinutes,
    bool Enabled,
    string Status,
    string? ConnectionError,
    DateTimeOffset? LastCheckedOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn,
    Guid? ConnectionId,
    string? ImapHost = null,
    int ImapPort = EmailIntakeRules.DefaultImapPort)
{
    public static EmailSourceDto From(EmailSource s) => new(
        s.Id, s.Name, s.Type.ToString(), s.Account, s.MailboxAddress, s.Folder, s.AllowedSenders, s.SubjectContains, s.OnlyUnread,
        s.IgnoreInlineImages, s.AfterImport.ToString(), s.ImportedFolder, s.FailedFolder, s.MaxRetries, s.PollIntervalMinutes,
        s.Enabled, s.Status.ToString(), s.ConnectionError, s.LastCheckedOn, s.CreatedOn, s.UpdatedOn, s.ConnectionId, s.ImapHost, s.ImapPort);
}

/// <summary>Live mode sends <c>ConnectionId</c> from the sign-in popup; fake mode sends <c>Account</c>.</summary>
public sealed record ReconnectEmailSourceRequest(string? Account, Guid? ConnectionId);

/// <summary>Tells the client whether sign-in is real (Live) or simulated (Fake) and which providers are configured.</summary>
/// <summary><see cref="ReadOnlyProviders"/>: providers configured for read-only access (testing); their sources can only use "Leave in mailbox".</summary>
public sealed record EmailIntakeSettingsDto(string ConnectorMode, IReadOnlyDictionary<string, bool> Providers, IReadOnlyList<string>? ReadOnlyProviders = null);

public sealed record OAuthStartRequest(string ClientOrigin);

public sealed record EmailConnectionCheckDto(string Name, bool Passed, string? Detail);

public sealed record EmailConnectionTestResultDto(bool Succeeded, IReadOnlyList<EmailConnectionCheckDto> Checks, string Mode);

public sealed record EmailActivityDto(
    Guid Id,
    Guid SourceId,
    string SourceName,
    DateTimeOffset ReceivedOn,
    string From,
    string Subject,
    int AttachmentCount,
    string Result,
    string Detail,
    IReadOnlyList<Guid> DocumentIds,
    DateTimeOffset OccurredOn)
{
    public static EmailActivityDto Create(EmailActivity a) =>
        new(a.Id, a.SourceId, a.SourceName, a.ReceivedOn, a.From, a.Subject, a.AttachmentCount, a.Result.ToString(), a.Detail, a.DocumentIds, a.OccurredOn);
}

public sealed record EmailActivityPageDto(IReadOnlyList<EmailActivityDto> Items, int Page, int PageSize, int Total);

/// <summary>Development-only message pushed into the fake mailbox.</summary>
public sealed record SimulatedMessageRequest
{
    public string From { get; init; } = string.Empty;

    public string Subject { get; init; } = string.Empty;

    public IReadOnlyList<SimulatedAttachment> Attachments { get; init; } = Array.Empty<SimulatedAttachment>();
}

public sealed record SimulatedAttachment(string FileName, string ContentType, string ContentBase64, bool IsInline = false);
