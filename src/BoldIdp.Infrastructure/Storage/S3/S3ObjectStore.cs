using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Bold.IDP.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage.S3;

/// <summary>
/// Amazon S3 and S3-compatible services (MinIO, Ceph, NetApp StorageGRID, Wasabi).
/// Credentials come from <see cref="S3StorageOptions.AccessKeyId"/>/<see cref="S3StorageOptions.SecretAccessKey"/> or,
/// when empty, from the default AWS credential chain (environment, instance role, profile).
/// </summary>
public sealed class S3ObjectStore : IObjectStore, IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly S3StorageOptions _options;
    private readonly bool _isCompatibleService;

    public S3ObjectStore(IOptions<StorageOptions> options)
    {
        _options = options.Value.S3;
        if (string.IsNullOrWhiteSpace(_options.BucketName))
        {
            throw new InvalidOperationException("Storage:S3:BucketName is required when Storage:Provider is S3.");
        }

        var config = new AmazonS3Config { ForcePathStyle = _options.ForcePathStyle };
        _isCompatibleService = !string.IsNullOrWhiteSpace(_options.ServiceUrl);
        if (_isCompatibleService)
        {
            config.ServiceURL = _options.ServiceUrl;
            config.AuthenticationRegion = string.IsNullOrWhiteSpace(_options.Region) ? "us-east-1" : _options.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(string.IsNullOrWhiteSpace(_options.Region) ? "us-east-1" : _options.Region);
        }

        _client = string.IsNullOrWhiteSpace(_options.AccessKeyId)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(_options.AccessKeyId, _options.SecretAccessKey), config);
    }

    public string ProviderName => StorageProviderNames.S3;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var body = await StorageKey.EnsureSeekableAsync(content, cancellationToken);
        try
        {
            var request = new PutObjectRequest
            {
                BucketName = _options.BucketName,
                Key = StorageKey.Normalize(key),
                InputStream = body,
                ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
                AutoCloseStream = false
            };

            if (_isCompatibleService)
            {
                // Several S3-compatible services do not accept aws-chunked uploads.
                request.UseChunkEncoding = false;
            }

            await _client.PutObjectAsync(request, cancellationToken);
        }
        finally
        {
            if (!ReferenceEquals(body, content))
            {
                await body.DisposeAsync();
            }
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _client.GetObjectAsync(_options.BucketName, StorageKey.Normalize(key), cancellationToken);
            // Buffer so the HTTP response is released at once and callers get a seekable stream (viewer range requests).
            var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            return buffer;
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.GetObjectMetadataAsync(_options.BucketName, StorageKey.Normalize(key), cancellationToken);
            return true;
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var normalized = StorageKey.Normalize(key);
        if (!await ExistsAsync(normalized, cancellationToken))
        {
            return false;
        }

        await _client.DeleteObjectAsync(_options.BucketName, normalized, cancellationToken);
        return true;
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.CreateBucketIfMissing)
        {
            return;
        }

        if (!await AmazonS3Util.DoesS3BucketExistV2Async(_client, _options.BucketName))
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.BucketName, UseClientRegion = true }, cancellationToken);
        }
    }

    public void Dispose() => _client.Dispose();
}
