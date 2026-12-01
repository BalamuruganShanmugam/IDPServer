using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Bold.IDP.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage.AzureBlob;

/// <summary>
/// Azure Blob Storage (and Azurite for local testing). Uses a connection string, or an account URL with
/// <see cref="DefaultAzureCredential"/> (managed identity, workload identity, environment credentials).
/// </summary>
public sealed class AzureBlobObjectStore : IObjectStore
{
    private readonly BlobContainerClient _container;
    private readonly bool _createIfMissing;

    public AzureBlobObjectStore(IOptions<StorageOptions> options)
    {
        var azure = options.Value.AzureBlob;
        if (string.IsNullOrWhiteSpace(azure.ContainerName))
        {
            throw new InvalidOperationException("Storage:AzureBlob:ContainerName is required when Storage:Provider is AzureBlob.");
        }

        if (!string.IsNullOrWhiteSpace(azure.ConnectionString))
        {
            _container = new BlobContainerClient(azure.ConnectionString, azure.ContainerName);
        }
        else if (!string.IsNullOrWhiteSpace(azure.AccountUrl))
        {
            _container = new BlobServiceClient(new Uri(azure.AccountUrl), new DefaultAzureCredential()).GetBlobContainerClient(azure.ContainerName);
        }
        else
        {
            throw new InvalidOperationException("Set Storage:AzureBlob:ConnectionString or Storage:AzureBlob:AccountUrl when Storage:Provider is AzureBlob.");
        }

        _createIfMissing = azure.CreateContainerIfMissing;
    }

    public string ProviderName => StorageProviderNames.AzureBlob;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var blob = _container.GetBlobClient(StorageKey.Normalize(key));
        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType }
        };

        await blob.UploadAsync(content, uploadOptions, cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _container.GetBlobClient(StorageKey.Normalize(key)).DownloadContentAsync(cancellationToken);
            var buffer = new MemoryStream(response.Value.Content.ToArray(), writable: false);
            return buffer;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await _container.GetBlobClient(StorageKey.Normalize(key)).ExistsAsync(cancellationToken);
        return response.Value;
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await _container.GetBlobClient(StorageKey.Normalize(key)).DeleteIfExistsAsync(cancellationToken: cancellationToken);
        return response.Value;
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_createIfMissing)
        {
            await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        }
    }
}
