using Bold.IDP.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage.Local;

/// <summary>
/// Stores files under <see cref="StorageOptions.RootPath"/> (in Docker: a mounted volume).
/// Accepts relative keys (current format) and absolute paths under the root written by earlier versions.
/// </summary>
public sealed class LocalObjectStore : IObjectStore
{
    private const int BufferSize = 81920;
    private readonly string _root;

    public LocalObjectStore(IOptions<StorageOptions> options)
    {
        var configured = options.Value.RootPath;
        var root = Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? Path.Combine("storage", "documents") : configured);
        Directory.CreateDirectory(root);
        _root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public string ProviderName => StorageProviderNames.Local;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? _root);

        // Write to a temporary file first, so readers never see a half-written file.
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var target = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                await content.CopyToAsync(target, cancellationToken);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = Resolve(key);
        if (!File.Exists(path))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Task.FromResult<Stream?>(stream);
    }

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(File.Exists(Resolve(key)));

    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = Resolve(key);
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        File.Delete(path);
        return Task.FromResult(true);
    }

    public Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    private string Resolve(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Storage path is required.", nameof(key));
        }

        var fullPath = Path.IsPathRooted(key)
            ? Path.GetFullPath(key.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar))
            : Path.GetFullPath(Path.Combine(_root, StorageKey.Normalize(key).Replace('/', Path.DirectorySeparatorChar)));

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(_root, comparison))
        {
            throw new InvalidOperationException("The storage path is outside the configured storage root.");
        }

        return fullPath;
    }
}
