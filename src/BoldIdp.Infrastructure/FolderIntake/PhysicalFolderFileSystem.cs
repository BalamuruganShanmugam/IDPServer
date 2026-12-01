using BoldIdp.Application.FolderIntake;

namespace BoldIdp.Infrastructure.FolderIntake;

/// <summary>Local disk access for watched folders (S-009D §4). Runs as the server's own account.</summary>
public sealed class PhysicalFolderFileSystem : IFolderFileSystem
{
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool IsReparsePoint(string path)
    {
        try
        {
            return Directory.Exists(path) && new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public IReadOnlyList<FolderFileInfo> ListFiles(string folder, bool recursive, IReadOnlyCollection<string> excludedFolders)
    {
        var result = new List<FolderFileInfo>();
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            var info = new DirectoryInfo(current);
            FileInfo[] files;
            DirectoryInfo[] children;
            try
            {
                files = info.GetFiles();
                children = recursive ? info.GetDirectories() : Array.Empty<DirectoryInfo>();
            }
            catch (Exception ex) when (current != folder && ex is UnauthorizedAccessException or IOException)
            {
                continue; // an unreadable subfolder must not stop the whole folder
            }

            foreach (var file in files)
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                result.Add(new FolderFileInfo(
                    file.FullName,
                    file.Name,
                    file.Length,
                    new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                    file.Attributes.HasFlag(FileAttributes.Hidden) || file.Attributes.HasFlag(FileAttributes.System)));
            }

            foreach (var child in children)
            {
                // Linked folders could lead outside the allowed roots; Processed/Failed hold finished files.
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint) || child.Attributes.HasFlag(FileAttributes.Hidden)
                    || excludedFolders.Any(e => string.Equals(Trim(e), Trim(child.FullName), StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                pending.Push(child.FullName);
            }
        }

        return result;
    }

    public IReadOnlyList<string> ListDirectories(string folder) =>
        new DirectoryInfo(folder).EnumerateDirectories().Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden)).Select(d => d.FullName).ToArray();

    public async Task<byte[]?> TryReadExclusiveAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[stream.Length];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            return read == buffer.Length ? buffer : buffer[..read];
        }
        catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
        {
            return null; // sharing violation: another program still has the file open
        }
    }

    public void EnsureDirectory(string path) => Directory.CreateDirectory(path);

    public string MoveToFolder(string file, string folder)
    {
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(file);
        var extension = Path.GetExtension(file);
        var target = Path.Combine(folder, name + extension);
        for (var n = 2; File.Exists(target); n++)
        {
            target = Path.Combine(folder, $"{name} ({n}){extension}");
        }

        File.Move(file, target, overwrite: false);
        return target;
    }

    public void Delete(string file) => File.Delete(file);

    public bool CanWrite(string folder)
    {
        var probe = Path.Combine(folder, $".boldidp-{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(probe)) File.Delete(probe);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
            }
        }
    }

    private static string Trim(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
