namespace Bold.IDP.Infrastructure.Storage;

/// <summary>
/// The five file operations Bold IDP needs, implemented once per storage provider (Local, S3, Azure Blob, Google Cloud Storage).
/// Keys are forward-slash paths such as <c>2026/11/3f2c…pdf</c>; the application stores the key in <c>StoragePath</c>.
/// </summary>
public interface IObjectStore
{
    /// <summary>Provider name, for logs and health output.</summary>
    string ProviderName { get; }

    /// <summary>Writes (or overwrites) an object.</summary>
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>Opens an object for reading, or returns <c>null</c> when it does not exist. The caller disposes the stream.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Deletes an object. Returns <c>false</c> when it did not exist.</summary>
    Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Prepares the store at start-up (for example creates the bucket or container when configured to).</summary>
    Task EnsureReadyAsync(CancellationToken cancellationToken = default);
}

/// <summary>Builds and validates storage keys. Keys never contain <c>..</c> segments or backslashes.</summary>
public static class StorageKey
{
    /// <summary>Builds <c>{prefix}{yyyy}/{MM}/{id}{extension}</c>.</summary>
    public static string Build(string? prefix, DateTimeOffset utcNow, Guid id, string? extension)
    {
        var ext = string.IsNullOrWhiteSpace(extension) ? string.Empty : extension.Trim();
        if (ext.Length > 0 && !ext.StartsWith('.'))
        {
            ext = "." + ext;
        }

        var key = $"{utcNow:yyyy}/{utcNow:MM}/{id:D}{ext}";
        var normalizedPrefix = NormalizePrefix(prefix);
        return Normalize(normalizedPrefix + key);
    }

    /// <summary>Normalizes a key to forward slashes and rejects empty, rooted-traversal or <c>..</c> keys.</summary>
    public static string Normalize(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Storage path is required.", nameof(key));
        }

        var segments = key.Replace('\\', '/').Trim().Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            throw new InvalidOperationException("The storage path is not valid.");
        }

        return string.Join('/', segments);
    }

    private static string NormalizePrefix(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return string.Empty;
        }

        var trimmed = prefix.Replace('\\', '/').Trim().Trim('/');
        return trimmed.Length == 0 ? string.Empty : trimmed + "/";
    }

    /// <summary>Copies a stream to memory when it cannot seek (some SDKs need the length up front).</summary>
    public static async Task<Stream> EnsureSeekableAsync(Stream content, CancellationToken cancellationToken)
    {
        if (content.CanSeek)
        {
            return content;
        }

        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        return buffer;
    }
}
