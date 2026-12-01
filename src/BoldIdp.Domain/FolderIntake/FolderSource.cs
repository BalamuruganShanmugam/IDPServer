using System.Text.RegularExpressions;

namespace BoldIdp.Domain.FolderIntake;

/// <summary>What happens to a file after it is imported (S-009D §3). Move is the default.</summary>
public enum FolderAfterImport
{
    Move = 0,
    Delete = 1
}

public enum FolderSourceStatus
{
    Active = 0,
    Paused = 1,
    NeedsAttention = 2
}

public sealed record FolderSourceValidationError(string Field, string Message);

public sealed class FolderSourceValidationException : Exception
{
    public FolderSourceValidationException(IReadOnlyList<FolderSourceValidationError> errors)
        : base("The watched folder is not valid.")
    {
        Errors = errors;
    }

    public IReadOnlyList<FolderSourceValidationError> Errors { get; }
}

/// <summary>Single source of the S-009D rules shared by the aggregate, the scanner and the tests.</summary>
public static class FolderIntakeRules
{
    public const int MaxNameLength = 100;
    public const int MaxPatternLength = 100;

    /// <summary>File types offered for watched folders (PDF, JPG, PNG), keyed by type name.</summary>
    public static IReadOnlyDictionary<string, string[]> Extensions { get; } = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["PDF"] = new[] { ".pdf" },
        ["JPG"] = new[] { ".jpg", ".jpeg" },
        ["PNG"] = new[] { ".png" }
    };

    public static IReadOnlyList<string> FileTypes { get; } = new[] { "PDF", "JPG", "PNG" };

    public static IReadOnlyList<int> SettleSeconds { get; } = new[] { 10, 30, 60, 120 };

    public static IReadOnlyList<int> PollIntervalsMinutes { get; } = new[] { 1, 5, 15, 60 };

    public static IReadOnlyList<int> RetryCounts { get; } = new[] { 1, 3, 5 };

    private static readonly char[] InvalidNameChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    /// <summary>The type name (PDF, JPG, PNG) of a file, or null when it is not one of them.</summary>
    public static string? TypeOf(string fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty);
        return Extensions.FirstOrDefault(e => e.Value.Contains(extension, StringComparer.OrdinalIgnoreCase)).Key;
    }

    /// <summary>Office lock files, partial downloads and temp files are never imported or logged.</summary>
    public static bool IsTemporary(string fileName)
    {
        var name = fileName ?? string.Empty;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith('.') || extension is ".tmp" or ".part" or ".crdownload" or ".partial";
    }

    /// <summary>Case-insensitive match with * (any text) and ? (one character). Empty pattern matches everything.</summary>
    public static bool MatchesPattern(string fileName, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        var regex = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(fileName ?? string.Empty, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>A single folder name: no path separators or wildcards, not "." or "..".</summary>
    public static bool IsSingleFolderName(string? name)
    {
        var value = (name ?? string.Empty).Trim();
        return value.Length is > 0 and <= 100 && value != "." && value != ".." && value.IndexOfAny(InvalidNameChars) < 0;
    }

    /// <summary>Shape checks that need no configuration: absolute, local (not UNC), no ".." segment.</summary>
    public static string? PathShapeError(string? path)
    {
        var value = (path ?? string.Empty).Trim();
        if (value.Length == 0) return "Choose the folder to watch.";
        if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal)) return "Network shares are not supported yet. Use a folder on the Bold IDP server.";
        if (!Path.IsPathFullyQualified(value)) return "Enter a full folder path, for example D:\\BoldIdpIntake\\Invoices.";
        if (value.Split('\\', '/').Any(s => s == "..")) return "The path cannot contain \"..\".";
        return null;
    }
}

/// <summary>Values a caller can set on a watched folder.</summary>
public sealed record FolderSourceSettings(
    string Name,
    string Path,
    bool IncludeSubfolders,
    IReadOnlyList<string> FileTypes,
    string? NamePattern,
    int SettleSeconds,
    FolderAfterImport AfterImport,
    string? ProcessedFolder,
    string FailedFolder,
    int MaxRetries,
    int PollIntervalMinutes,
    bool Enabled);

/// <summary>Stored form of a watched folder (file store).</summary>
public sealed record FolderSourceSnapshot(
    Guid Id,
    Guid TenantId,
    FolderSourceSettings Settings,
    string? ConnectionError,
    DateTimeOffset? LastCheckedOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn);

/// <summary>A local folder Bold IDP watches for documents (S-009D). Tenant scoped.</summary>
public sealed class FolderSource
{
    private FolderSource(Guid id, Guid tenantId, FolderSourceSettings settings, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        CreatedOn = now;
        Apply(settings, now);
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public string Name { get; private set; } = string.Empty;

    public string Path { get; private set; } = string.Empty;

    public bool IncludeSubfolders { get; private set; }

    public IReadOnlyList<string> FileTypes { get; private set; } = Array.Empty<string>();

    public string? NamePattern { get; private set; }

    public int SettleSeconds { get; private set; }

    public FolderAfterImport AfterImport { get; private set; }

    public string? ProcessedFolder { get; private set; }

    public string FailedFolder { get; private set; } = "Failed";

    public int MaxRetries { get; private set; }

    public int PollIntervalMinutes { get; private set; }

    public bool Enabled { get; private set; }

    public string? ConnectionError { get; private set; }

    public DateTimeOffset? LastCheckedOn { get; private set; }

    public DateTimeOffset CreatedOn { get; }

    public DateTimeOffset UpdatedOn { get; private set; }

    public FolderSourceStatus Status => !Enabled ? FolderSourceStatus.Paused : ConnectionError is not null ? FolderSourceStatus.NeedsAttention : FolderSourceStatus.Active;

    public static FolderSource Create(Guid tenantId, FolderSourceSettings settings, DateTimeOffset now)
    {
        Validate(settings);
        return new FolderSource(Guid.NewGuid(), tenantId, settings, now);
    }

    public void Update(FolderSourceSettings settings, DateTimeOffset now)
    {
        Validate(settings);
        var pathChanged = !string.Equals(Path, settings.Path.Trim(), StringComparison.OrdinalIgnoreCase);
        Apply(settings, now);
        if (pathChanged)
        {
            ConnectionError = null;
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
        UpdatedOn = now;
    }

    /// <summary>Check again: clears the error and makes the folder due immediately.</summary>
    public void CheckAgain(DateTimeOffset now)
    {
        ConnectionError = null;
        LastCheckedOn = null;
        UpdatedOn = now;
    }

    public void MarkNeedsAttention(string reason, DateTimeOffset now)
    {
        ConnectionError = string.IsNullOrWhiteSpace(reason) ? "The folder could not be read." : reason;
        UpdatedOn = now;
    }

    public void RecordCheck(DateTimeOffset now) => LastCheckedOn = now;

    public bool IsDue(DateTimeOffset now) =>
        Status == FolderSourceStatus.Active && (LastCheckedOn is null || LastCheckedOn.Value.AddMinutes(PollIntervalMinutes) <= now);

    public FolderSourceSnapshot ToSnapshot() => new(
        Id, TenantId,
        new FolderSourceSettings(Name, Path, IncludeSubfolders, FileTypes, NamePattern, SettleSeconds, AfterImport, ProcessedFolder, FailedFolder, MaxRetries, PollIntervalMinutes, Enabled),
        ConnectionError, LastCheckedOn, CreatedOn, UpdatedOn);

    /// <summary>Rebuilds a stored folder without re-validating, so a rule change never makes saved folders unreadable.</summary>
    public static FolderSource FromSnapshot(FolderSourceSnapshot snapshot)
    {
        var source = new FolderSource(snapshot.Id, snapshot.TenantId, snapshot.Settings, snapshot.CreatedOn)
        {
            ConnectionError = snapshot.ConnectionError,
            LastCheckedOn = snapshot.LastCheckedOn
        };
        source.UpdatedOn = snapshot.UpdatedOn;
        return source;
    }

    /// <summary>Rules that need no configuration. The allowed-root check is done by the application (it needs settings).</summary>
    public static void Validate(FolderSourceSettings s)
    {
        var errors = new List<FolderSourceValidationError>();
        void Add(string field, string message) => errors.Add(new FolderSourceValidationError(field, message));

        if (string.IsNullOrWhiteSpace(s.Name)) Add("name", "Enter a name.");
        else if (s.Name.Trim().Length > FolderIntakeRules.MaxNameLength) Add("name", $"Use {FolderIntakeRules.MaxNameLength} characters or fewer.");

        if (FolderIntakeRules.PathShapeError(s.Path) is { } pathError) Add("path", pathError);

        var types = (s.FileTypes ?? Array.Empty<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        if (types.Length == 0) Add("fileTypes", "Choose at least one file type.");
        else if (types.Any(t => !FolderIntakeRules.FileTypes.Contains(t.Trim(), StringComparer.OrdinalIgnoreCase))) Add("fileTypes", "Only PDF, JPG and PNG are supported.");

        if (!string.IsNullOrWhiteSpace(s.NamePattern) && (s.NamePattern.Trim().Length > FolderIntakeRules.MaxPatternLength || s.NamePattern.IndexOfAny(new[] { '\\', '/' }) >= 0))
        {
            Add("namePattern", "Use a file name pattern such as INV_*.pdf (no folders).");
        }

        if (!FolderIntakeRules.SettleSeconds.Contains(s.SettleSeconds)) Add("settleSeconds", "Choose 10, 30, 60 or 120 seconds.");
        if (!Enum.IsDefined(s.AfterImport)) Add("afterImport", "Choose Move or Delete.");

        var move = s.AfterImport == FolderAfterImport.Move;
        if (move && !FolderIntakeRules.IsSingleFolderName(s.ProcessedFolder)) Add("processedFolder", "Enter a folder name (no slashes).");
        if (!FolderIntakeRules.IsSingleFolderName(s.FailedFolder)) Add("failedFolder", "Enter a folder name (no slashes).");
        else if (move && string.Equals(s.FailedFolder.Trim(), s.ProcessedFolder?.Trim(), StringComparison.OrdinalIgnoreCase)) Add("failedFolder", "Use different folders for processed and failed files.");

        if (!FolderIntakeRules.RetryCounts.Contains(s.MaxRetries)) Add("maxRetries", "Choose 1, 3 or 5 retries.");
        if (!FolderIntakeRules.PollIntervalsMinutes.Contains(s.PollIntervalMinutes)) Add("pollIntervalMinutes", "Choose 1, 5, 15 or 60 minutes.");

        if (errors.Count > 0)
        {
            throw new FolderSourceValidationException(errors);
        }
    }

    private void Apply(FolderSourceSettings s, DateTimeOffset now)
    {
        Name = s.Name.Trim();
        Path = s.Path.Trim().TrimEnd('\\', '/');
        if (Path.Length == 2 && Path[1] == ':') Path += "\\";
        IncludeSubfolders = s.IncludeSubfolders;
        FileTypes = FolderIntakeRules.FileTypes.Where(t => (s.FileTypes ?? Array.Empty<string>()).Contains(t, StringComparer.OrdinalIgnoreCase)).ToArray();
        NamePattern = string.IsNullOrWhiteSpace(s.NamePattern) ? null : s.NamePattern.Trim();
        SettleSeconds = s.SettleSeconds;
        AfterImport = s.AfterImport;
        ProcessedFolder = s.AfterImport == FolderAfterImport.Move ? s.ProcessedFolder?.Trim() : null;
        FailedFolder = s.FailedFolder.Trim();
        MaxRetries = s.MaxRetries;
        PollIntervalMinutes = s.PollIntervalMinutes;
        Enabled = s.Enabled;
        UpdatedOn = now;
    }
}
