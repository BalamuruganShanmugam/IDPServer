using Bold.IDP.Application.Abstractions.Storage;
using Bold.IDP.Infrastructure.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage.Local;

public sealed class LocalDocumentStorageService : IDocumentStorageService
{
    private readonly string _rootPath;

    public LocalDocumentStorageService(IOptions<StorageOptions> options)
    {
        var configuredRoot = options.Value.RootPath;
        _rootPath = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine("storage", "documents")
            : configuredRoot);

        Directory.CreateDirectory(_rootPath);
    }

    public async Task<string> SaveAsync(
        IFormFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);

        var utcNow = DateTime.UtcNow;
        var yearFolder = utcNow.Year.ToString("0000");
        var monthFolder = utcNow.Month.ToString("00");
        var extension = Path.GetExtension(file.FileName);
        var fileName = string.IsNullOrWhiteSpace(extension)
            ? Guid.NewGuid().ToString("D")
            : $"{Guid.NewGuid():D}{extension}";

        var physicalDirectory = Path.Combine(_rootPath, yearFolder, monthFolder);
        Directory.CreateDirectory(physicalDirectory);

        var storagePath = NormalizePath(Path.Combine(_rootPath, yearFolder, monthFolder, fileName));
        var fullPath = GetValidatedFullPath(storagePath);

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? _rootPath);

        await using var target = new FileStream(
            fullPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);

        await using var source = file.OpenReadStream();
        await source.CopyToAsync(target, cancellationToken);

        return storagePath;
    }

    public Task<Stream> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = GetValidatedFullPath(storagePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The requested document could not be found.", storagePath);
        }

        Stream stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);

        return Task.FromResult(stream);
    }

    public Task<bool> ExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = GetValidatedFullPath(storagePath);
        return Task.FromResult(File.Exists(fullPath));
    }

    public Task DeleteAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = GetValidatedFullPath(storagePath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    private string GetValidatedFullPath(string storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            throw new ArgumentException("Storage path is required.", nameof(storagePath));
        }

        var normalizedStoragePath = storagePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(normalizedStoragePath);
        var root = EnsureRootWithSeparator(_rootPath);

        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The storage path is outside the configured storage root.");
        }

        return fullPath;
    }

    private static string NormalizePath(string path)
    {
        return path.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string EnsureRootWithSeparator(string rootPath)
    {
        return Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
               + Path.DirectorySeparatorChar;
    }
}
