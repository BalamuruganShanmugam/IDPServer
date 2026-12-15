using System.Net;
using Bold.IDP.Infrastructure.Options;
using Google;
using Google.Cloud.Storage.V1;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage.GoogleCloud;

/// <summary>
/// Google Cloud Storage. Credentials come from a service account key (file or JSON) or, when neither is set,
/// from Application Default Credentials (GOOGLE_APPLICATION_CREDENTIALS, workload identity, metadata server).
/// </summary>
public sealed class GoogleCloudObjectStore : IObjectStore, IDisposable
{
    private readonly StorageClient _client;
    private readonly GoogleCloudStorageOptions _options;

    public GoogleCloudObjectStore(IOptions<StorageOptions> options)
    {
        _options = options.Value.GoogleCloudStorage;
        if (string.IsNullOrWhiteSpace(_options.BucketName))
        {
            throw new InvalidOperationException("Storage:GoogleCloudStorage:BucketName is required when Storage:Provider is GoogleCloudStorage.");
        }

        var builder = new StorageClientBuilder();
        if (!string.IsNullOrWhiteSpace(_options.BaseUri))
        {
            builder.BaseUri = _options.BaseUri;
        }

        if (_options.UnauthenticatedAccess)
        {
            builder.UnauthenticatedAccess = true;
        }
        else if (!string.IsNullOrWhiteSpace(_options.CredentialsJson))
        {
#pragma warning disable CS0618 // Obsolete credential properties; moving to CredentialFactory changes how keys load.
            builder.JsonCredentials = _options.CredentialsJson;
        }
        else if (!string.IsNullOrWhiteSpace(_options.CredentialsFile))
        {
            builder.CredentialsPath = _options.CredentialsFile;
#pragma warning restore CS0618
        }

        _client = builder.Build();
    }

    public string ProviderName => StorageProviderNames.GoogleCloudStorage;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        await _client.UploadObjectAsync(
            _options.BucketName,
            StorageKey.Normalize(key),
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            content,
            cancellationToken: cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var buffer = new MemoryStream();
        try
        {
            await _client.DownloadObjectAsync(_options.BucketName, StorageKey.Normalize(key), buffer, cancellationToken: cancellationToken);
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            await buffer.DisposeAsync();
            return null;
        }

        buffer.Position = 0;
        return buffer;
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.GetObjectAsync(_options.BucketName, StorageKey.Normalize(key), cancellationToken: cancellationToken);
            return true;
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.DeleteObjectAsync(_options.BucketName, StorageKey.Normalize(key), cancellationToken: cancellationToken);
            return true;
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.CreateBucketIfMissing)
        {
            return;
        }

        try
        {
            await _client.GetBucketAsync(_options.BucketName, cancellationToken: cancellationToken);
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            if (string.IsNullOrWhiteSpace(_options.ProjectId))
            {
                throw new InvalidOperationException("Storage:GoogleCloudStorage:ProjectId is required to create the bucket.", exception);
            }

            await _client.CreateBucketAsync(_options.ProjectId, _options.BucketName, cancellationToken: cancellationToken);
        }
    }

    public void Dispose() => _client.Dispose();
}
