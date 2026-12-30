using System.Text.RegularExpressions;

namespace BoldIdp.Domain.EmailIntake;

/// <summary>Values a caller can set on an email source. Credentials are never part of it (S-009C §2, §6).</summary>
public sealed record EmailSourceSettings(
    string Name,
    EmailSourceType Type,
    string Account,
    string? MailboxAddress,
    string Folder,
    IReadOnlyList<string> AllowedSenders,
    string? SubjectContains,
    bool OnlyUnread,
    bool IgnoreInlineImages,
    AfterImportAction AfterImport,
    string? ImportedFolder,
    string FailedFolder,
    int MaxRetries,
    int PollIntervalMinutes,
    bool Enabled,
    Guid? ConnectionId = null,
    string? ImapHost = null,
    int ImapPort = EmailIntakeRules.DefaultImapPort);

/// <summary>Stored form of an email source (database). Holds no credentials; tokens live with the mailbox connection.</summary>
public sealed record EmailSourceSnapshot(
    Guid Id,
    Guid TenantId,
    EmailSourceSettings Settings,
    string? ConnectionError,
    DateTimeOffset? LastCheckedOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn,
    int UnreachableChecks = 0,
    string? UnreachableReason = null);

/// <summary>A mailbox Bold IDP watches for document attachments (S-009C). Tenant scoped.</summary>
public sealed class EmailSource
{
    private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private EmailSource(Guid id, Guid tenantId, EmailSourceSettings settings, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        CreatedOn = now;
        Apply(settings, now);
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public string Name { get; private set; } = string.Empty;

    public EmailSourceType Type { get; private set; }

    public string Account { get; private set; } = string.Empty;

    /// <summary>Signed-in mailbox connection (Live mode). Null with the fake connector.</summary>
    public Guid? ConnectionId { get; private set; }

    public string? MailboxAddress { get; private set; }

    /// <summary>Generic IMAP: server name. The username is <see cref="Account"/>; the password is held encrypted by the connection store, never here.</summary>
    public string? ImapHost { get; private set; }

    public int ImapPort { get; private set; } = EmailIntakeRules.DefaultImapPort;

    public string Folder { get; private set; } = "Inbox";

    public IReadOnlyList<string> AllowedSenders { get; private set; } = Array.Empty<string>();

    public string? SubjectContains { get; private set; }

    public bool OnlyUnread { get; private set; }

    public bool IgnoreInlineImages { get; private set; }

    public AfterImportAction AfterImport { get; private set; }

    public string? ImportedFolder { get; private set; }

    public string FailedFolder { get; private set; } = "Failed";

    public int MaxRetries { get; private set; }

    public int PollIntervalMinutes { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>A problem that stops the checks until someone corrects the source, such as a refused sign-in.</summary>
    public string? ConnectionError { get; private set; }

    /// <summary>Checks in a row that could not reach the mailbox. The source is still checked and recovers by itself.</summary>
    public int UnreachableChecks { get; private set; }

    public string? UnreachableReason { get; private set; }

    /// <summary>What to show the user: the connection error, or why the mailbox has not been reachable for some time.</summary>
    public string? Problem => ConnectionError ?? (UnreachableChecks >= EmailIntakeRules.AttentionAfterUnreachableChecks ? UnreachableReason : null);

    public DateTimeOffset? LastCheckedOn { get; private set; }

    public DateTimeOffset CreatedOn { get; }

    public DateTimeOffset UpdatedOn { get; private set; }

    public EmailSourceStatus Status => !Enabled ? EmailSourceStatus.Paused : Problem is not null ? EmailSourceStatus.NeedsAttention : EmailSourceStatus.Active;

    /// <summary>The mailbox the connector opens: the shared or user mailbox for Microsoft 365, the account itself for Gmail.</summary>
    public string MailboxToOpen => Type == EmailSourceType.Microsoft365 && !string.IsNullOrWhiteSpace(MailboxAddress) ? MailboxAddress! : Account;

    public static EmailSource Create(Guid tenantId, EmailSourceSettings settings, DateTimeOffset now)
    {
        Validate(settings);
        return new EmailSource(Guid.NewGuid(), tenantId, settings, now);
    }

    public void Update(EmailSourceSettings settings, DateTimeOffset now)
    {
        Validate(settings);
        var accountChanged = !string.Equals(Account, settings.Account.Trim(), StringComparison.OrdinalIgnoreCase) || Type != settings.Type || ConnectionId != settings.ConnectionId
            || !string.Equals(ImapHost, settings.ImapHost?.Trim(), StringComparison.OrdinalIgnoreCase) || ImapPort != settings.ImapPort;
        Apply(settings, now);
        if (accountChanged)
        {
            ConnectionError = null;
            RecordReachable();
        }
    }

    public void Pause(DateTimeOffset now)
    {
        Enabled = false;
        UpdatedOn = now;
    }

    public void Resume(DateTimeOffset now)
    {
        Enabled = true;
        RecordReachable();
        UpdatedOn = now;
    }

    /// <summary>Resets the check timer so the source is polled on the next tick (Sync / Poll now).</summary>
    public void PollNow(DateTimeOffset now)
    {
        LastCheckedOn = null;
        UpdatedOn = now;
    }

    /// <summary>Sign in again: sets the account (and connection) and clears the connection error so polling restarts.</summary>
    public void Reconnect(string account, Guid? connectionId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(account))
        {
            throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("account", "Sign in first.") });
        }

        Account = account.Trim();
        ConnectionId = connectionId;
        ConnectionError = null;
        RecordReachable();
        UpdatedOn = now;
    }

    public EmailSourceSnapshot ToSnapshot() => new(
        Id, TenantId,
        new EmailSourceSettings(Name, Type, Account, MailboxAddress, Folder, AllowedSenders, SubjectContains, OnlyUnread, IgnoreInlineImages,
            AfterImport, ImportedFolder, FailedFolder, MaxRetries, PollIntervalMinutes, Enabled, ConnectionId, ImapHost, ImapPort),
        ConnectionError, LastCheckedOn, CreatedOn, UpdatedOn, UnreachableChecks, UnreachableReason);

    /// <summary>Rebuilds a stored source without re-validating, so a rule change never makes saved sources unreadable.</summary>
    public static EmailSource FromSnapshot(EmailSourceSnapshot snapshot)
    {
        var source = new EmailSource(snapshot.Id, snapshot.TenantId, snapshot.Settings, snapshot.CreatedOn)
        {
            ConnectionError = snapshot.ConnectionError,
            LastCheckedOn = snapshot.LastCheckedOn,
            UnreachableChecks = snapshot.UnreachableChecks,
            UnreachableReason = snapshot.UnreachableReason
        };
        source.UpdatedOn = snapshot.UpdatedOn;
        return source;
    }

    public void MarkNeedsAttention(string reason, DateTimeOffset now)
    {
        ConnectionError = string.IsNullOrWhiteSpace(reason) ? "The mailbox could not be reached." : reason;
        UpdatedOn = now;
    }

    /// <summary>A check could not reach the mailbox (outage, throttling or a wrong server name).</summary>
    public void RecordUnreachable(string reason)
    {
        UnreachableChecks++;
        UnreachableReason = string.IsNullOrWhiteSpace(reason) ? "The mailbox could not be reached." : reason;
    }

    public void RecordReachable()
    {
        UnreachableChecks = 0;
        UnreachableReason = null;
    }

    public void RecordCheck(DateTimeOffset now) => LastCheckedOn = now;

    /// <summary>True when the source should be polled now (S-009C §4.1).</summary>
    public bool IsDue(DateTimeOffset now) =>
        Enabled && ConnectionError is null && (LastCheckedOn is null || LastCheckedOn.Value.AddMinutes(PollIntervalMinutes) <= now);

    public static void Validate(EmailSourceSettings s)
    {
        var errors = new List<EmailSourceValidationError>();
        void Add(string field, string message) => errors.Add(new EmailSourceValidationError(field, message));

        if (string.IsNullOrWhiteSpace(s.Name)) Add("name", "Enter a name.");
        else if (s.Name.Trim().Length > EmailIntakeRules.MaxNameLength) Add("name", $"Use {EmailIntakeRules.MaxNameLength} characters or fewer.");

        if (!Enum.IsDefined(s.Type)) Add("type", "Choose Microsoft 365, Gmail or IMAP.");
        if (string.IsNullOrWhiteSpace(s.Account)) Add("account", s.Type == EmailSourceType.Imap ? "Enter the username." : "Sign in first.");

        if (s.Type == EmailSourceType.Imap)
        {
            if (string.IsNullOrWhiteSpace(s.ImapHost)) Add("imapHost", "Enter the IMAP server.");
            else if (!EmailIntakeRules.IsValidImapHost(s.ImapHost)) Add("imapHost", "Enter a valid server name, such as imap.example.com.");
            if (s.ImapPort is < 1 or > 65535) Add("imapPort", "Enter a port from 1 to 65535.");
        }

        if (s.Type == EmailSourceType.Microsoft365 && (string.IsNullOrWhiteSpace(s.MailboxAddress) || !EmailPattern.IsMatch(s.MailboxAddress.Trim())))
        {
            Add("mailboxAddress", "Enter a valid mailbox address.");
        }

        if (string.IsNullOrWhiteSpace(s.Folder)) Add("folder", "Choose a folder or label to watch.");

        if (!EmailIntakeRules.IsAllowedAction(s.Type, s.OnlyUnread, s.AfterImport))
        {
            Add("afterImport", s.OnlyUnread
                ? "This action is not available for this mailbox type."
                : "Mark as read actions need \"Only unread messages\"; choose another action.");
        }

        var needsImported = EmailIntakeRules.RequiresImportedFolder(s.AfterImport);
        if (needsImported && string.IsNullOrWhiteSpace(s.ImportedFolder)) Add("importedFolder", "Enter the folder for imported emails.");

        if (string.IsNullOrWhiteSpace(s.FailedFolder))
        {
            Add("failedFolder", s.Type == EmailSourceType.Gmail ? "Enter the label for emails that fail." : "Enter the folder for emails that fail.");
        }
        else if (string.Equals(s.FailedFolder.Trim(), s.Folder?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Add("failedFolder", "Use a different folder from the one being watched.");
        }
        else if (needsImported && string.Equals(s.FailedFolder.Trim(), s.ImportedFolder?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Add("failedFolder", "Use different folders for imported and failed emails.");
        }

        if (!EmailIntakeRules.AllowedRetryCounts.Contains(s.MaxRetries)) Add("maxRetries", "Choose 1, 3 or 5 retries.");
        if (!EmailIntakeRules.PollIntervalsFor(s.Type).Contains(s.PollIntervalMinutes))
        {
            Add("pollIntervalMinutes", s.Type == EmailSourceType.Imap ? "Choose 1, 5, 15 or 60 minutes." : "Choose 5, 15 or 60 minutes.");
        }

        if (errors.Count > 0)
        {
            throw new EmailSourceValidationException(errors);
        }
    }

    private void Apply(EmailSourceSettings s, DateTimeOffset now)
    {
        Name = s.Name.Trim();
        Type = s.Type;
        Account = s.Account.Trim();
        ConnectionId = s.ConnectionId;
        ImapHost = s.Type == EmailSourceType.Imap ? s.ImapHost?.Trim() : null;
        ImapPort = s.Type == EmailSourceType.Imap ? s.ImapPort : EmailIntakeRules.DefaultImapPort;
        MailboxAddress = s.Type == EmailSourceType.Microsoft365 ? s.MailboxAddress?.Trim() : null;
        Folder = s.Folder.Trim();
        AllowedSenders = EmailIntakeRules.ParseSenders(s.AllowedSenders);
        SubjectContains = string.IsNullOrWhiteSpace(s.SubjectContains) ? null : s.SubjectContains.Trim();
        OnlyUnread = s.OnlyUnread;
        IgnoreInlineImages = s.IgnoreInlineImages;
        AfterImport = s.AfterImport;
        ImportedFolder = EmailIntakeRules.RequiresImportedFolder(s.AfterImport) ? s.ImportedFolder?.Trim() : null;
        FailedFolder = s.FailedFolder.Trim();
        MaxRetries = s.MaxRetries;
        PollIntervalMinutes = s.PollIntervalMinutes;
        Enabled = s.Enabled;
        UpdatedOn = now;
    }
}

/// <summary>One entry of the Email activity log (S-009C §2).</summary>
public sealed record EmailActivity(
    Guid Id,
    Guid TenantId,
    Guid SourceId,
    string SourceName,
    DateTimeOffset ReceivedOn,
    string From,
    string Subject,
    int AttachmentCount,
    EmailActivityResult Result,
    string Detail,
    IReadOnlyList<Guid> DocumentIds,
    DateTimeOffset OccurredOn);
