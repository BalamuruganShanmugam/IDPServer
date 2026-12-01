using BoldIdp.Domain.SftpIntake;

namespace BoldIdp.Application.SftpIntake;

/// <summary>
/// Create, update and test body (S-009F). A null secret means "keep the saved value" when <see cref="Id"/> names a saved source,
/// and "none" otherwise.
/// </summary>
public sealed record SftpSourceRequest
{
    /// <summary>Only for test: lets the server use the saved credentials of this source for fields left empty.</summary>
    public Guid? Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 22;

    public string Username { get; init; } = string.Empty;

    public string AuthMethod { get; init; } = nameof(SftpAuthMethod.Password);

    public string? Password { get; init; }

    public string? PrivateKey { get; init; }

    public string? PrivateKeyPassphrase { get; init; }

    public string? HostKeyFingerprint { get; init; }

    public string SourceFolder { get; init; } = "/incoming";

    public bool IncludeSubfolders { get; init; }

    public string AfterImport { get; init; } = nameof(SftpAfterImport.Move);

    public string? ProcessedFolder { get; init; } = "/processed";

    public string? FailedFolder { get; init; } = "/failed";

    public int PollIntervalMinutes { get; init; } = 5;

    public bool Enabled { get; init; }
}

/// <summary>A source as the client sees it. Credentials are reported only as "saved or not".</summary>
public sealed record SftpSourceDto(
    Guid Id,
    string Name,
    string? Description,
    string Host,
    int Port,
    string Username,
    string AuthMethod,
    bool HasPassword,
    bool HasPrivateKey,
    bool HasPrivateKeyPassphrase,
    string? PrivateKeyInfo,
    string? HostKeyFingerprint,
    string SourceFolder,
    bool IncludeSubfolders,
    string AfterImport,
    string? ProcessedFolder,
    string? FailedFolder,
    int PollIntervalMinutes,
    bool Enabled,
    string Status,
    string? LastError,
    int ConsecutiveFailures,
    DateTimeOffset? LastCheckedOn,
    DateTimeOffset? NextPollOn,
    int ImportedToday,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn)
{
    public static SftpSourceDto From(SftpSource s, int importedToday) => new(
        s.Id, s.Settings.Name, s.Settings.Description, s.Settings.Host, s.Settings.Port, s.Settings.Username, s.Settings.AuthMethod.ToString(),
        s.Secrets.ProtectedPassword is not null, s.Secrets.ProtectedPrivateKey is not null, s.Secrets.ProtectedPassphrase is not null, s.Secrets.PrivateKeyInfo,
        s.Settings.HostKeyFingerprint, s.Settings.SourceFolder, s.Settings.IncludeSubfolders, s.Settings.AfterImport.ToString(), s.Settings.ProcessedFolder,
        s.Settings.FailedFolder, s.Settings.PollIntervalMinutes, s.Enabled && !s.Halted, s.Status.ToString(), s.Status is SftpSourceStatus.Warning or SftpSourceStatus.Error ? s.LastError ?? s.WarningMessage : null,
        s.ConsecutiveFailures, s.LastCheckedOn, s.NextPollOn, importedToday, s.CreatedOn, s.UpdatedOn);
}

public sealed record SftpCheckDto(string Name, string Status, string? Detail)
{
    public static SftpCheckDto Passed(string name, string? detail = null) => new(name, "Passed", detail);

    public static SftpCheckDto Failed(string name, string? detail) => new(name, "Failed", detail);

    public static SftpCheckDto Warning(string name, string? detail) => new(name, "Warning", detail);
}

public sealed record SftpHostKeyDto(string KeyType, string Fingerprint);

public sealed record SftpTestResultDto(bool Succeeded, SftpHostKeyDto? HostKey, bool HostKeyChanged, IReadOnlyList<SftpCheckDto> Checks);

public sealed record SftpIntakeSettingsDto(bool Enabled, int MaxFileSizeMb, IReadOnlyList<string> FileTypes);
