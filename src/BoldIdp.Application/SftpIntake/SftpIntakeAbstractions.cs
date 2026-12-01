using BoldIdp.Domain.SftpIntake;

namespace BoldIdp.Application.SftpIntake;

/// <summary>Configuration section "SftpIntake" (S-009F §1.1).</summary>
public sealed class SftpIntakeOptions
{
    public const string SectionName = "SftpIntake";

    public bool Enabled { get; set; } = true;

    public int MaxFileSizeMb { get; set; } = 50;

    /// <summary>A file is imported only when its size and modified time are unchanged for this long.</summary>
    public int StabilitySeconds { get; set; } = 30;

    public int MaxFilesPerCycle { get; set; } = 500;

    public int ConnectTimeoutSeconds { get; set; } = 15;

    public int TestTimeoutSeconds { get; set; } = 10;

    public int OperationTimeoutSeconds { get; set; } = 30;

    /// <summary>How often the scheduler looks for due sources.</summary>
    public int SchedulerTickSeconds { get; set; } = 30;

    /// <summary>Ledger rows for files no longer on the server are dropped after this many days.</summary>
    public int LedgerRetentionDays { get; set; } = 90;

    /// <summary>A file that could not be moved or deleted for this long puts the source in Warning.</summary>
    public int PostActionWarningHours { get; set; } = 24;
}

public enum SftpErrorCode
{
    Unknown = 0,
    DnsFailed,
    HostUnreachable,
    Timeout,
    HostKeyMismatch,
    AuthFailed,
    NotFound,
    PermissionDenied,
    FileTooLarge,
    ContentMismatch,
    DownloadIncomplete
}

/// <summary>The key the server presented during the handshake.</summary>
public sealed record SftpHostKey(string KeyType, string Fingerprint);

/// <summary>A connection or file operation failed. <see cref="PresentedKey"/> is set whenever the handshake got that far.</summary>
public sealed class SftpConnectorException : Exception
{
    public SftpConnectorException(SftpErrorCode code, string message, SftpHostKey? presentedKey = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        PresentedKey = presentedKey;
    }

    public SftpErrorCode Code { get; }

    public SftpHostKey? PresentedKey { get; }

    /// <summary>Network problems that may pass on their own; the file is retried.</summary>
    public bool IsTransient => Code is SftpErrorCode.Timeout or SftpErrorCode.HostUnreachable or SftpErrorCode.DownloadIncomplete or SftpErrorCode.Unknown;
}

/// <summary>Everything needed to open a session. Secrets are plain text here and must never be logged.</summary>
public sealed record SftpConnectionRequest(
    string Host,
    int Port,
    string Username,
    SftpAuthMethod AuthMethod,
    string? Password,
    string? PrivateKey,
    string? Passphrase,
    string? ExpectedFingerprint,
    TimeSpan ConnectTimeout,
    TimeSpan OperationTimeout);

/// <summary>A regular file on the server. <see cref="RelativePath"/> is relative to the source folder, with forward slashes.</summary>
public sealed record SftpRemoteFile(string FullPath, string RelativePath, string Name, long Length, DateTimeOffset LastWriteUtc);

/// <summary>Result of reading a private key at save time. <see cref="Description"/> is shown in the UI, never the key.</summary>
public sealed record SftpKeyInfo(string KeyType, string Description);

/// <summary>The SSH library behind a narrow port, so the processor and service are tested with an in-memory fake.</summary>
public interface ISftpConnector
{
    /// <summary>
    /// Opens a session. Throws <see cref="SftpConnectorException"/> with <see cref="SftpErrorCode.HostKeyMismatch"/> before sending
    /// credentials when <see cref="SftpConnectionRequest.ExpectedFingerprint"/> is set and differs.
    /// </summary>
    Task<ISftpSession> ConnectAsync(SftpConnectionRequest request, CancellationToken cancellationToken = default);

    /// <summary>Parses a private key. Throws <see cref="SftpSourceValidationException"/> (field privateKey or privateKeyPassphrase).</summary>
    SftpKeyInfo InspectKey(string privateKey, string? passphrase);
}

/// <summary>One open SFTP session. Paths are absolute with forward slashes. Failures throw <see cref="SftpConnectorException"/>.</summary>
public interface ISftpSession : IDisposable
{
    SftpHostKey HostKey { get; }

    bool DirectoryExists(string path);

    bool FileExists(string path);

    /// <summary>Regular files below <paramref name="root"/>; skips symbolic links, excluded folders and folders deeper than <paramref name="maxDepth"/>.</summary>
    IReadOnlyList<SftpRemoteFile> ListFiles(string root, bool recursive, int maxDepth, IReadOnlyCollection<string> excludedFolders);

    /// <summary>Downloads a whole file, refusing more than <paramref name="maxBytes"/>.</summary>
    byte[] Download(string path, long maxBytes);

    /// <summary>Creates the folder and any missing parents.</summary>
    void EnsureDirectory(string path);

    void Rename(string fromPath, string toPath);

    void Delete(string path);

    void WriteSmallFile(string path, byte[] content);
}

public interface ISftpSourceRepository
{
    Task SaveAsync(SftpSource source, CancellationToken cancellationToken = default);

    Task<SftpSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SftpSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SftpSource>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);
}

/// <summary>Files each source has seen (S-009F ledger). Loaded and saved per source once per poll cycle.</summary>
public interface ISftpLedger
{
    Task<IReadOnlyList<SftpLedgerEntry>> LoadAsync(Guid sourceId, CancellationToken cancellationToken = default);

    Task ReplaceAsync(Guid sourceId, IReadOnlyCollection<SftpLedgerEntry> entries, CancellationToken cancellationToken = default);

    Task DeleteSourceAsync(Guid sourceId, CancellationToken cancellationToken = default);
}

/// <summary>Encrypts SFTP credentials at rest (ASP.NET Core Data Protection in production).</summary>
public interface ISftpSecretProtector
{
    string Protect(string secret);

    string Unprotect(string protectedSecret);
}

/// <summary>Sends one file through the normal upload pipeline with SourceSystem "Sftp".</summary>
public interface ISftpDocumentIngestor
{
    Task<Guid> IngestAsync(Guid tenantId, string fileName, byte[] content, CancellationToken cancellationToken = default);
}

public sealed class SftpSourceNotFoundException : Exception
{
    public SftpSourceNotFoundException(Guid id) : base($"SFTP source '{id}' was not found.") { }
}

/// <summary>Remote path helpers shared by the processor and the service.</summary>
public static class SftpPaths
{
    public static string Combine(string folder, string relative)
    {
        var left = SftpIntakeRules.NormalizeRemotePath(folder);
        var right = (relative ?? string.Empty).Replace('\\', '/').TrimStart('/');
        return left == "/" ? "/" + right : $"{left}/{right}";
    }

    public static string Parent(string path)
    {
        var value = SftpIntakeRules.NormalizeRemotePath(path);
        var index = value.LastIndexOf('/');
        return index <= 0 ? "/" : value[..index];
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or below it.</summary>
    public static bool IsSameOrBelow(string path, string folder)
    {
        var p = SftpIntakeRules.NormalizeRemotePath(path);
        var f = SftpIntakeRules.NormalizeRemotePath(folder);
        return string.Equals(p, f, StringComparison.Ordinal) || p.StartsWith(f == "/" ? "/" : f + "/", StringComparison.Ordinal);
    }

    /// <summary>"name_20261129T104512Z.pdf" and, when that is taken too, "name_20261129T104512Z_1.pdf", "…_2.pdf" and so on.</summary>
    public static string FreeName(ISftpSession session, string folder, string fileName, DateTimeOffset now)
    {
        var target = Combine(folder, fileName);
        if (!session.FileExists(target))
        {
            return target;
        }

        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var extension = System.IO.Path.GetExtension(fileName);
        var stamped = $"{stem}_{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}";
        target = Combine(folder, stamped + extension);
        for (var n = 1; session.FileExists(target); n++)
        {
            target = Combine(folder, $"{stamped}_{n}{extension}");
        }

        return target;
    }
}
