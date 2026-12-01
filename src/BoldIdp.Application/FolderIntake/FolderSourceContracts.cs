using BoldIdp.Domain.FolderIntake;

namespace BoldIdp.Application.FolderIntake;

/// <summary>Create/update body for a watched folder (S-009D §5).</summary>
public sealed record FolderSourceRequest
{
    public string Name { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public bool IncludeSubfolders { get; init; }

    public IReadOnlyList<string>? FileTypes { get; init; }

    public string? NamePattern { get; init; }

    public int SettleSeconds { get; init; } = 30;

    public string AfterImport { get; init; } = nameof(FolderAfterImport.Move);

    public string? ProcessedFolder { get; init; } = "Processed";

    public string FailedFolder { get; init; } = "Failed";

    public int MaxRetries { get; init; } = 3;

    public int PollIntervalMinutes { get; init; } = 5;

    public bool Enabled { get; init; } = true;
}

public sealed record FolderSourceDto(
    Guid Id,
    string Name,
    string Path,
    bool IncludeSubfolders,
    IReadOnlyList<string> FileTypes,
    string? NamePattern,
    int SettleSeconds,
    string AfterImport,
    string? ProcessedFolder,
    string FailedFolder,
    int MaxRetries,
    int PollIntervalMinutes,
    bool Enabled,
    string Status,
    string? ConnectionError,
    DateTimeOffset? LastCheckedOn,
    int ImportedToday,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn)
{
    public static FolderSourceDto From(FolderSource s, int importedToday) => new(
        s.Id, s.Name, s.Path, s.IncludeSubfolders, s.FileTypes, s.NamePattern, s.SettleSeconds, s.AfterImport.ToString(), s.ProcessedFolder,
        s.FailedFolder, s.MaxRetries, s.PollIntervalMinutes, s.Enabled, s.Status.ToString(), s.ConnectionError, s.LastCheckedOn, importedToday,
        s.CreatedOn, s.UpdatedOn);
}

public sealed record FolderCheckDto(string Name, bool Passed, string? Detail);

public sealed record FolderTestResultDto(bool Succeeded, IReadOnlyList<FolderCheckDto> Checks);

/// <summary>What the client needs to draw the dialog.</summary>
public sealed record FolderIntakeSettingsDto(bool Enabled, IReadOnlyList<string> AllowedRoots, IReadOnlyList<string> FileTypes, int MaxFileSizeMb);

/// <summary>Subfolders of <see cref="Path"/>; with no path, the allowed roots. <see cref="Parent"/> is null at a root.</summary>
public sealed record FolderBrowseDto(string? Path, string? Parent, IReadOnlyList<string> Folders);
