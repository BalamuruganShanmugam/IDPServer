using System.Net;
using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SftpIntake;

public enum SftpAuthMethod
{
    Password = 0,
    PrivateKey = 1,
    PasswordAndKey = 2
}

/// <summary>What happens to a file once Bold IDP accepts it (S-009F §1.1). Move is the default.</summary>
public enum SftpAfterImport
{
    Move = 0,
    Delete = 1,
    Leave = 2
}

public enum SftpSourceStatus
{
    Draft = 0,
    Running = 1,
    Warning = 2,
    Error = 3,
    Paused = 4
}

public enum SftpLedgerStatus
{
    Seen = 0,
    Imported = 1,
    Failed = 2,
    PostActionPending = 3
}

public sealed record SftpSourceValidationError(string Field, string Message);

public sealed class SftpSourceValidationException : Exception
{
    public SftpSourceValidationException(IReadOnlyList<SftpSourceValidationError> errors)
        : base("The SFTP source is not valid.")
    {
        Errors = errors;
    }

    public IReadOnlyList<SftpSourceValidationError> Errors { get; }

    public static SftpSourceValidationException For(string field, string message) => new(new[] { new SftpSourceValidationError(field, message) });
}

/// <summary>Single source of the S-009F rules shared by the aggregate, the processor and the tests.</summary>
public static class SftpIntakeRules
{
    public const int MinNameLength = 3;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;
    public const int MaxHostLength = 253;
    public const int MaxUsernameLength = 128;
    public const int MaxPathLength = 1024;
    public const int MaxSubfolderDepth = 10;
    public const int MaxKeyBytes = 16 * 1024;
    public const int WarningAfterFailures = 3;
    public const int ErrorAfterFailures = 10;
    public const int MaxTransientAttempts = 3;

    public static IReadOnlyList<string> FileTypes { get; } = new[] { "PDF", "JPG", "PNG" };

    public static IReadOnlyList<int> PollIntervalsMinutes { get; } = new[] { 1, 5, 15, 30, 60 };

    private static readonly Regex HostName = new(@"^(?=.{1,253}$)(?!-)[A-Za-z0-9-]{1,63}(?<!-)(\.(?!-)[A-Za-z0-9-]{1,63}(?<!-))*\.?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Sha256Fingerprint = new(@"^SHA256:[A-Za-z0-9+/]{43}=?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Md5Fingerprint = new(@"^(MD5:)?([0-9a-fA-F]{2}:){15}[0-9a-fA-F]{2}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>PDF, JPG or PNG for a supported extension (case-insensitive), otherwise null.</summary>
    public static string? TypeOf(string fileName) => System.IO.Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
    {
        ".pdf" => "PDF",
        ".jpg" or ".jpeg" => "JPG",
        ".png" => "PNG",
        _ => null
    };

    /// <summary>Hidden files and partial uploads are never imported or logged.</summary>
    public static bool IsTemporary(string fileName)
    {
        var name = fileName ?? string.Empty;
        var extension = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return name.StartsWith('.') || name.StartsWith("~$", StringComparison.Ordinal)
            || extension is ".tmp" or ".part" or ".filepart" or ".partial" or ".crdownload";
    }

    /// <summary>The first bytes match the type: PDF "%PDF", PNG signature, JPEG SOI marker.</summary>
    public static bool ContentMatches(string type, ReadOnlySpan<byte> content) => type switch
    {
        "PDF" => content.Length >= 4 && content[0] == 0x25 && content[1] == 0x50 && content[2] == 0x44 && content[3] == 0x46,
        "PNG" => content.Length >= 8 && content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47
            && content[4] == 0x0D && content[5] == 0x0A && content[6] == 0x1A && content[7] == 0x0A,
        "JPG" => content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF,
        _ => false
    };

    /// <summary>Forward slashes, no trailing slash (root stays "/").</summary>
    public static string NormalizeRemotePath(string? path)
    {
        var value = (path ?? string.Empty).Trim().Replace('\\', '/');
        return value.Length > 1 ? value.TrimEnd('/') : value;
    }

    public static string? RemotePathError(string? path, bool required)
    {
        var value = NormalizeRemotePath(path);
        if (value.Length == 0) return required ? "Enter a folder path, for example /incoming." : null;
        if (!value.StartsWith('/')) return "Start the path with /, for example /incoming.";
        if (value.Split('/').Any(s => s == "..")) return "The path cannot contain \"..\".";
        if (value.Length > MaxPathLength) return $"Use {MaxPathLength} characters or fewer.";
        return null;
    }

    public static string? HostError(string? host)
    {
        var value = (host ?? string.Empty).Trim();
        if (value.Length == 0) return "Enter the SFTP server host name.";
        if (Regex.IsMatch(value, @"^[a-zA-Z][a-zA-Z0-9+.-]*://", RegexOptions.None, TimeSpan.FromMilliseconds(100))) return "Enter the host name only, without sftp://.";
        if (value.Length > MaxHostLength) return $"Use {MaxHostLength} characters or fewer.";
        if (IPAddress.TryParse(value.Trim('[', ']'), out _)) return null;
        return HostName.IsMatch(value) ? null : "Enter a valid host name or IP address, for example sftp.company.com.";
    }

    /// <summary>Empty is allowed (host key not verified). Returns the stored form or the error.</summary>
    public static (string? Value, string? Error) NormalizeFingerprint(string? fingerprint)
    {
        var value = (fingerprint ?? string.Empty).Trim();
        if (value.Length == 0) return (null, null);
        if (Sha256Fingerprint.IsMatch(value)) return (value.TrimEnd('='), null);
        if (Md5Fingerprint.IsMatch(value)) return (value.StartsWith("MD5:", StringComparison.OrdinalIgnoreCase) ? "MD5:" + value[4..].ToLowerInvariant() : "MD5:" + value.ToLowerInvariant(), null);
        return (null, "Use the SHA256:… form shown by Test connection or by ssh-keygen -l.");
    }

    public static bool UsesPassword(SftpAuthMethod method) => method is SftpAuthMethod.Password or SftpAuthMethod.PasswordAndKey;

    public static bool UsesKey(SftpAuthMethod method) => method is SftpAuthMethod.PrivateKey or SftpAuthMethod.PasswordAndKey;
}

/// <summary>Values a caller can set on an SFTP source. Credentials are kept apart in <see cref="SftpSourceSecrets"/>.</summary>
public sealed record SftpSourceSettings(
    string Name,
    string? Description,
    string Host,
    int Port,
    string Username,
    SftpAuthMethod AuthMethod,
    string? HostKeyFingerprint,
    string SourceFolder,
    bool IncludeSubfolders,
    SftpAfterImport AfterImport,
    string? ProcessedFolder,
    string? FailedFolder,
    int PollIntervalMinutes);

/// <summary>Credentials, already encrypted by the application. Never returned by the API.</summary>
public sealed record SftpSourceSecrets(string? ProtectedPassword, string? ProtectedPrivateKey, string? ProtectedPassphrase, string? PrivateKeyInfo)
{
    public static SftpSourceSecrets None { get; } = new(null, null, null, null);
}

/// <summary>Stored form of an SFTP source (file store).</summary>
public sealed record SftpSourceSnapshot(
    Guid Id,
    Guid TenantId,
    SftpSourceSettings Settings,
    SftpSourceSecrets Secrets,
    bool Enabled,
    bool Started,
    bool Halted,
    int ConsecutiveFailures,
    DateTimeOffset? FirstFailureOn,
    string? LastError,
    string? WarningMessage,
    DateTimeOffset? LastCheckedOn,
    DateTimeOffset? NextPollOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn);

/// <summary>One file a source has seen, keyed by its path relative to the source folder (S-009F §1.1 ledger).</summary>
public sealed record SftpLedgerEntry(
    Guid SourceId,
    string RelativePath,
    long Size,
    long ModifiedUnixSeconds,
    SftpLedgerStatus Status,
    DateTimeOffset FirstSeenOn,
    int Attempts,
    Guid? DocumentId,
    string? LastError,
    DateTimeOffset? PostActionFailingSince,
    DateTimeOffset UpdatedOn)
{
    public bool SameVersion(long size, long modifiedUnixSeconds) => Size == size && ModifiedUnixSeconds == modifiedUnixSeconds;
}

/// <summary>A folder on a customer SFTP server that Bold IDP polls for documents (S-009F). Tenant scoped.</summary>
public sealed class SftpSource
{
    private SftpSource(Guid id, Guid tenantId, SftpSourceSettings settings, SftpSourceSecrets secrets, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        CreatedOn = now;
        Secrets = secrets;
        Apply(settings, now);
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public SftpSourceSettings Settings { get; private set; } = null!;

    public SftpSourceSecrets Secrets { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>False until the source is started the first time (status Draft).</summary>
    public bool Started { get; private set; }

    /// <summary>Polling stopped by the connector (status Error) until an administrator resumes.</summary>
    public bool Halted { get; private set; }

    public int ConsecutiveFailures { get; private set; }

    public DateTimeOffset? FirstFailureOn { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>A problem that does not stop polling, for example a file that could not be moved for 24 hours.</summary>
    public string? WarningMessage { get; private set; }

    public DateTimeOffset? LastCheckedOn { get; private set; }

    public DateTimeOffset? NextPollOn { get; private set; }

    public DateTimeOffset CreatedOn { get; }

    public DateTimeOffset UpdatedOn { get; private set; }

    public string Name => Settings.Name;

    public SftpSourceStatus Status =>
        !Started ? SftpSourceStatus.Draft
        : Halted ? SftpSourceStatus.Error
        : !Enabled ? SftpSourceStatus.Paused
        : ConsecutiveFailures >= SftpIntakeRules.WarningAfterFailures || WarningMessage is not null ? SftpSourceStatus.Warning
        : SftpSourceStatus.Running;

    public static SftpSource Create(Guid tenantId, SftpSourceSettings settings, SftpSourceSecrets secrets, bool start, DateTimeOffset now)
    {
        Validate(settings);
        var source = new SftpSource(Guid.NewGuid(), tenantId, settings, secrets, now);
        if (start)
        {
            source.Resume(now);
        }

        return source;
    }

    /// <summary>Applies new settings. A change of server, account or folders clears errors and polls at the next tick.</summary>
    public void Update(SftpSourceSettings settings, SftpSourceSecrets secrets, DateTimeOffset now)
    {
        Validate(settings);
        var connectionChanged = !string.Equals(Settings.Host, settings.Host.Trim(), StringComparison.OrdinalIgnoreCase)
            || Settings.Port != settings.Port
            || !string.Equals(Settings.Username, settings.Username.Trim(), StringComparison.Ordinal)
            || Settings.AuthMethod != settings.AuthMethod
            || !string.Equals(Settings.HostKeyFingerprint, SftpIntakeRules.NormalizeFingerprint(settings.HostKeyFingerprint).Value, StringComparison.Ordinal)
            || !string.Equals(Settings.SourceFolder, SftpIntakeRules.NormalizeRemotePath(settings.SourceFolder), StringComparison.Ordinal)
            || !ReferenceEquals(Secrets, secrets) && Secrets != secrets;
        Apply(settings, now);
        Secrets = secrets;
        if (connectionChanged)
        {
            ClearProblems();
            NextPollOn = null;
        }
    }

    public void Pause(DateTimeOffset now)
    {
        Enabled = false;
        UpdatedOn = now;
    }

    /// <summary>Starts a Draft source, resumes a Paused one, or restarts one in Error.</summary>
    public void Resume(DateTimeOffset now)
    {
        Enabled = true;
        Started = true;
        Halted = false;
        ClearProblems();
        NextPollOn = null;
        UpdatedOn = now;
    }

    /// <summary>Poll now: due at the next scheduler tick.</summary>
    public void PollNow(DateTimeOffset now)
    {
        NextPollOn = null;
        UpdatedOn = now;
    }

    public bool IsDue(DateTimeOffset now) => Started && Enabled && !Halted && (NextPollOn is null || NextPollOn.Value <= now);

    /// <summary>A poll cycle finished. <paramref name="nextPoll"/> is earlier than the interval when files are waiting to settle.</summary>
    public void RecordSuccess(DateTimeOffset now, DateTimeOffset nextPoll, string? warning)
    {
        ConsecutiveFailures = 0;
        FirstFailureOn = null;
        LastError = null;
        WarningMessage = warning;
        LastCheckedOn = now;
        NextPollOn = nextPoll;
    }

    /// <summary>
    /// A poll cycle failed. Warning after 3 failures, Error (polling stops) after 10, at once on a host key mismatch,
    /// and when authentication has failed for 24 hours.
    /// </summary>
    public void RecordFailure(string reason, DateTimeOffset now, bool hostKeyMismatch, bool authenticationFailed)
    {
        ConsecutiveFailures++;
        FirstFailureOn ??= now;
        LastError = string.IsNullOrWhiteSpace(reason) ? "The SFTP server could not be read." : reason;
        LastCheckedOn = now;
        NextPollOn = now.AddMinutes(Settings.PollIntervalMinutes);
        if (hostKeyMismatch
            || ConsecutiveFailures >= SftpIntakeRules.ErrorAfterFailures
            || authenticationFailed && now - FirstFailureOn.Value >= TimeSpan.FromHours(24))
        {
            Halted = true;
        }
    }

    public SftpSourceSnapshot ToSnapshot() => new(
        Id, TenantId, Settings, Secrets, Enabled, Started, Halted, ConsecutiveFailures, FirstFailureOn, LastError, WarningMessage,
        LastCheckedOn, NextPollOn, CreatedOn, UpdatedOn);

    /// <summary>Rebuilds a stored source without re-validating, so a rule change never makes saved sources unreadable.</summary>
    public static SftpSource FromSnapshot(SftpSourceSnapshot s)
    {
        var source = new SftpSource(s.Id, s.TenantId, s.Settings, s.Secrets ?? SftpSourceSecrets.None, s.CreatedOn)
        {
            Enabled = s.Enabled,
            Started = s.Started,
            Halted = s.Halted,
            ConsecutiveFailures = s.ConsecutiveFailures,
            FirstFailureOn = s.FirstFailureOn,
            LastError = s.LastError,
            WarningMessage = s.WarningMessage,
            LastCheckedOn = s.LastCheckedOn,
            NextPollOn = s.NextPollOn
        };
        source.UpdatedOn = s.UpdatedOn;
        return source;
    }

    /// <summary>Rules that need no configuration or credentials. Credential presence is checked by the application.</summary>
    public static void Validate(SftpSourceSettings s)
    {
        var errors = new List<SftpSourceValidationError>();
        void Add(string field, string message) => errors.Add(new SftpSourceValidationError(field, message));

        var name = (s.Name ?? string.Empty).Trim();
        if (name.Length < SftpIntakeRules.MinNameLength) Add("name", $"Enter a name of at least {SftpIntakeRules.MinNameLength} characters.");
        else if (name.Length > SftpIntakeRules.MaxNameLength) Add("name", $"Use {SftpIntakeRules.MaxNameLength} characters or fewer.");
        if ((s.Description ?? string.Empty).Trim().Length > SftpIntakeRules.MaxDescriptionLength) Add("description", $"Use {SftpIntakeRules.MaxDescriptionLength} characters or fewer.");

        if (SftpIntakeRules.HostError(s.Host) is { } hostError) Add("host", hostError);
        if (s.Port is < 1 or > 65535) Add("port", "Enter a port number between 1 and 65535.");
        var user = (s.Username ?? string.Empty).Trim();
        if (user.Length == 0) Add("username", "Enter the user name.");
        else if (user.Length > SftpIntakeRules.MaxUsernameLength) Add("username", $"Use {SftpIntakeRules.MaxUsernameLength} characters or fewer.");
        if (!Enum.IsDefined(s.AuthMethod)) Add("authMethod", "Choose Password, SSH private key, or both.");

        if (SftpIntakeRules.NormalizeFingerprint(s.HostKeyFingerprint).Error is { } fingerprintError) Add("hostKeyFingerprint", fingerprintError);

        if (SftpIntakeRules.RemotePathError(s.SourceFolder, required: true) is { } sourceError) Add("sourceFolder", sourceError);
        if (!Enum.IsDefined(s.AfterImport)) Add("afterImport", "Choose Move, Delete or Leave.");
        var move = s.AfterImport == SftpAfterImport.Move;
        if (move && SftpIntakeRules.RemotePathError(s.ProcessedFolder, required: true) is { } processedError) Add("processedFolder", processedError);
        if (SftpIntakeRules.RemotePathError(s.FailedFolder, required: false) is { } failedError) Add("failedFolder", failedError);

        var source = SftpIntakeRules.NormalizeRemotePath(s.SourceFolder);
        var processed = SftpIntakeRules.NormalizeRemotePath(s.ProcessedFolder);
        var failed = SftpIntakeRules.NormalizeRemotePath(s.FailedFolder);
        if (move && processed.Length > 0 && string.Equals(processed, source, StringComparison.OrdinalIgnoreCase) && errors.All(e => e.Field != "processedFolder"))
        {
            Add("processedFolder", "Use a folder different from the source folder.");
        }

        if (failed.Length > 0 && errors.All(e => e.Field != "failedFolder"))
        {
            if (string.Equals(failed, source, StringComparison.OrdinalIgnoreCase)) Add("failedFolder", "Use a folder different from the source folder.");
            else if (move && string.Equals(failed, processed, StringComparison.OrdinalIgnoreCase)) Add("failedFolder", "Use different folders for processed and failed files.");
        }

        if (!SftpIntakeRules.PollIntervalsMinutes.Contains(s.PollIntervalMinutes)) Add("pollIntervalMinutes", "Choose 1, 5, 15, 30 or 60 minutes.");

        if (errors.Count > 0)
        {
            throw new SftpSourceValidationException(errors);
        }
    }

    private void ClearProblems()
    {
        ConsecutiveFailures = 0;
        FirstFailureOn = null;
        LastError = null;
        WarningMessage = null;
    }

    private void Apply(SftpSourceSettings s, DateTimeOffset now)
    {
        var move = s.AfterImport == SftpAfterImport.Move;
        var failed = SftpIntakeRules.NormalizeRemotePath(s.FailedFolder);
        Settings = s with
        {
            Name = s.Name.Trim(),
            Description = string.IsNullOrWhiteSpace(s.Description) ? null : s.Description.Trim(),
            Host = s.Host.Trim(),
            Username = s.Username.Trim(),
            HostKeyFingerprint = SftpIntakeRules.NormalizeFingerprint(s.HostKeyFingerprint).Value,
            SourceFolder = SftpIntakeRules.NormalizeRemotePath(s.SourceFolder),
            ProcessedFolder = move ? SftpIntakeRules.NormalizeRemotePath(s.ProcessedFolder) : null,
            FailedFolder = failed.Length == 0 ? null : failed
        };
        UpdatedOn = now;
    }
}
