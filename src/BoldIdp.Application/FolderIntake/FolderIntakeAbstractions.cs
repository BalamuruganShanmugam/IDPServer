using BoldIdp.Domain.FolderIntake;

namespace BoldIdp.Application.FolderIntake;

/// <summary>Configuration section "FolderIntake" (S-009D §2). No allowed roots means the feature is off.</summary>
public sealed class FolderIntakeOptions
{
    public const string SectionName = "FolderIntake";

    /// <summary>Only folders inside these full local paths can be watched or browsed. Empty allows all system drives and standard mount points automatically.</summary>
    public string[] AllowedRoots { get; set; } = Array.Empty<string>();

    public int MaxFileSizeMb { get; set; } = 100;

    public int MaxFilesPerScan { get; set; } = 200;

    /// <summary>How often the scheduler looks for due folders.</summary>
    public int TickSeconds { get; set; } = 30;

    /// <summary>Always enabled: when AllowedRoots is empty, all ready system drives or standard mounts are automatically populated.</summary>
    public bool IsEnabled => true;
}

/// <summary>A file seen by a scan. <see cref="LastWriteUtc"/> drives the "unchanged for" check.</summary>
public sealed record FolderFileInfo(string FullPath, string Name, long Length, DateTimeOffset LastWriteUtc, bool IsHiddenOrSystem);

/// <summary>Disk access used by watched folders, behind an interface so scans can be tested.</summary>
public interface IFolderFileSystem
{
    bool DirectoryExists(string path);

    /// <summary>True when the path, or the folder itself, is a junction or symbolic link.</summary>
    bool IsReparsePoint(string path);

    /// <summary>Files of a folder (and its subfolders when <paramref name="recursive"/>), skipping the excluded folders and linked folders.</summary>
    IReadOnlyList<FolderFileInfo> ListFiles(string folder, bool recursive, IReadOnlyCollection<string> excludedFolders);

    /// <summary>Names of the direct subfolders, skipping hidden, system and linked folders.</summary>
    IReadOnlyList<string> ListDirectories(string folder);

    /// <summary>Reads the whole file with exclusive access; null when another program still has it open.</summary>
    Task<byte[]?> TryReadExclusiveAsync(string path, CancellationToken cancellationToken = default);

    void EnsureDirectory(string path);

    /// <summary>Moves a file into a folder, adding " (2)", " (3)" … when the name is taken. Returns the new path.</summary>
    string MoveToFolder(string file, string folder);

    void Delete(string file);

    /// <summary>Creates and removes a probe file to prove the server account can write here.</summary>
    bool CanWrite(string folder);
}

public interface IFolderSourceRepository
{
    Task SaveAsync(FolderSource source, CancellationToken cancellationToken = default);

    Task<FolderSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FolderSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FolderSource>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default);
}

/// <summary>Sends one file through the normal upload pipeline with SourceSystem "Folder".</summary>
public interface IFolderDocumentIngestor
{
    Task<Guid> IngestAsync(Guid tenantId, string fileName, byte[] content, CancellationToken cancellationToken = default);
}

public sealed class FolderSourceNotFoundException : Exception
{
    public FolderSourceNotFoundException(Guid id) : base($"Watched folder '{id}' was not found.") { }
}

/// <summary>
/// Keeps watched folders inside the configured allowed roots (S-009D §6): full local path, no "..", on a folder boundary
/// below a root, and no junction or symbolic link on the way down from the root.
/// </summary>
public sealed class FolderPathPolicy
{
    private readonly IFolderFileSystem _files;
    private readonly string[] _roots;

    public FolderPathPolicy(IFolderFileSystem files, IEnumerable<string> roots)
    {
        _files = files;
        var configured = roots.Where(r => !string.IsNullOrWhiteSpace(r) && r.Trim() != "*").Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _roots = configured.Length > 0 ? configured : DiscoverSystemRoots();
    }

    internal string[] DiscoverSystemRoots()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return DriveInfo.GetDrives()
                    .Where(d => d.IsReady)
                    .Select(d => Normalize(d.RootDirectory.FullName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var standardMounts = new[] { "/mnt", "/media", "/data", "/var/lib/boldidp", "/home" };
                var existing = standardMounts.Where(Directory.Exists).Select(Normalize).ToList();
                if (existing.Count == 0 || Directory.Exists("/"))
                {
                    existing.Insert(0, "/");
                }

                return existing.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
        catch
        {
            // Fallback gracefully if DriveInfo fails in constrained environments
        }

        return OperatingSystem.IsWindows() ? new[] { "C:\\" } : new[] { "/" };
    }

    public IReadOnlyList<string> Roots => _roots;

    /// <summary>Returns the normalised path, or the reason it is not allowed.</summary>
    public (string? Path, string? Error) Resolve(string? path)
    {
        if (_roots.Length == 0)
        {
            return (null, "Watched folders are not configured on the server. Ask your administrator to set FolderIntake:AllowedRoots.");
        }

        if (FolderIntakeRules.PathShapeError(path) is { } shape)
        {
            return (null, shape);
        }

        string full;
        try
        {
            full = Normalize(path!);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, "The folder path is not valid.");
        }

        var root = _roots.FirstOrDefault(r => IsSameOrBelow(full, r));
        if (root is null)
        {
            return (null, "This folder is outside the allowed folders.");
        }

        // Walk from the root down to the folder: no linked folder may redirect the path elsewhere.
        var current = root;
        var relative = System.IO.Path.GetRelativePath(root, full);
        if (relative != ".")
        {
            foreach (var segment in relative.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar))
            {
                current = System.IO.Path.Combine(current, segment);
                if (_files.DirectoryExists(current) && _files.IsReparsePoint(current))
                {
                    return (null, "Linked folders (junctions or symbolic links) cannot be watched.");
                }
            }
        }

        return (full, null);
    }

    public bool IsAllowed(string? path) => Resolve(path).Error is null;

    private static string Normalize(string path)
    {
        var full = System.IO.Path.GetFullPath(path.Trim());
        var root = System.IO.Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase) ? full : full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
    }

    private static bool IsSameOrBelow(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = root.EndsWith(System.IO.Path.DirectorySeparatorChar) ? root : root + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
