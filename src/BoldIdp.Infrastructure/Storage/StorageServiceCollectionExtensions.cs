using System.Text;
using Bold.IDP.Infrastructure.Options;
using Bold.IDP.Infrastructure.Storage.AzureBlob;
using Bold.IDP.Infrastructure.Storage.GoogleCloud;
using Bold.IDP.Infrastructure.Storage.Local;
using Bold.IDP.Infrastructure.Storage.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bold.IDP.Infrastructure.Storage;

public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// Registers the object store chosen by <c>Storage:Provider</c> (Local, S3, AzureBlob, GoogleCloudStorage),
    /// a start-up check and a readiness health check. Application code only sees the storage interfaces.
    /// </summary>
    public static IServiceCollection AddBoldIdpObjectStorage(this IServiceCollection services)
    {
        services.AddSingleton<IObjectStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
            return ResolveProvider(options.Provider) switch
            {
                StorageProviderNames.S3 => ActivatorUtilities.CreateInstance<S3ObjectStore>(sp),
                StorageProviderNames.AzureBlob => ActivatorUtilities.CreateInstance<AzureBlobObjectStore>(sp),
                StorageProviderNames.GoogleCloudStorage => ActivatorUtilities.CreateInstance<GoogleCloudObjectStore>(sp),
                _ => ActivatorUtilities.CreateInstance<LocalObjectStore>(sp)
            };
        });

        services.AddHostedService<ObjectStorageStartupService>();
        services.AddHealthChecks().AddCheck<ObjectStorageHealthCheck>("storage", tags: ["ready"]);
        return services;
    }

    /// <summary>Maps accepted spellings to a provider name; unknown values stop the application with a clear message.</summary>
    public static string ResolveProvider(string? configured)
    {
        var value = (configured ?? string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "" or "local" or "filesystem" or "file" or "disk" => StorageProviderNames.Local,
            "s3" or "aws" or "awss3" or "amazons3" or "minio" => StorageProviderNames.S3,
            "azureblob" or "azure" or "azureblobstorage" or "blob" => StorageProviderNames.AzureBlob,
            "googlecloudstorage" or "gcs" or "google" or "googlecloud" => StorageProviderNames.GoogleCloudStorage,
            _ => throw new InvalidOperationException(
                $"Storage:Provider '{configured}' is not supported. Use Local, S3, AzureBlob or GoogleCloudStorage.")
        };
    }
}

/// <summary>Prepares the store at start-up and, when <c>Storage:VerifyOnStartup</c> is true, proves it can write, read and delete.</summary>
internal sealed class ObjectStorageStartupService : IHostedService
{
    private readonly IObjectStore _store;
    private readonly StorageOptions _options;
    private readonly ILogger<ObjectStorageStartupService> _logger;

    public ObjectStorageStartupService(IObjectStore store, IOptions<StorageOptions> options, ILogger<ObjectStorageStartupService> logger)
    {
        _store = store;
        _options = options.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureReadyAsync(cancellationToken);
        if (_options.VerifyOnStartup)
        {
            var key = $"_healthcheck/{Guid.NewGuid():N}.txt";
            var payload = Encoding.UTF8.GetBytes("bold-idp storage probe");
            try
            {
                await using (var upload = new MemoryStream(payload, writable: false))
                {
                    await _store.PutAsync(key, upload, "text/plain", cancellationToken);
                }

                await using (var read = await _store.OpenReadAsync(key, cancellationToken)
                    ?? throw new InvalidOperationException("The probe file was written but could not be read back."))
                {
                    using var copy = new MemoryStream();
                    await read.CopyToAsync(copy, cancellationToken);
                    if (!copy.ToArray().AsSpan().SequenceEqual(payload))
                    {
                        throw new InvalidOperationException("The probe file was read back with different content.");
                    }
                }

                await _store.DeleteAsync(key, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"Storage provider '{_store.ProviderName}' failed the start-up check (write, read, delete). Check the Storage settings.", exception);
            }
        }

        _logger.LogInformation("Document storage provider: {StorageProvider}", _store.ProviderName);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Readiness: a lookup of a key that does not exist must succeed (answer "not found") without an error.</summary>
internal sealed class ObjectStorageHealthCheck : IHealthCheck
{
    private readonly IObjectStore _store;

    public ObjectStorageHealthCheck(IObjectStore store) => _store = store;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _store.ExistsAsync($"_healthcheck/{Guid.NewGuid():N}", cancellationToken);
            return HealthCheckResult.Healthy($"Storage provider {_store.ProviderName} is reachable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy($"Storage provider {_store.ProviderName} is not reachable.", exception);
        }
    }
}
