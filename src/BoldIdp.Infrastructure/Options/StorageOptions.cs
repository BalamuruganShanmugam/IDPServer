namespace Bold.IDP.Infrastructure.Options;

/// <summary>
/// Where document files (originals, derived files) are kept. Bound to the <c>Storage</c> configuration section.
/// <para>
/// Docker example (environment variables): <c>Storage__Provider=S3</c>, <c>Storage__S3__BucketName=boldidp-files</c>.
/// </para>
/// </summary>
public sealed class StorageOptions
{
    /// <summary>Local (default), S3, AzureBlob or GoogleCloudStorage. Case-insensitive.</summary>
    public string Provider { get; init; } = StorageProviderNames.Local;

    /// <summary>Root folder for the Local provider. Mount a Docker volume here.</summary>
    public string RootPath { get; init; } = Path.Combine("storage", "documents");

    /// <summary>Optional folder prefix added in front of every object key (for example <c>boldidp/</c>), for all providers.</summary>
    public string Prefix { get; init; } = string.Empty;

    /// <summary>When true, the API writes, reads and deletes a small probe file at start-up and stops if storage is not usable.</summary>
    public bool VerifyOnStartup { get; init; }

    public S3StorageOptions S3 { get; init; } = new();

    public AzureBlobStorageOptions AzureBlob { get; init; } = new();

    public GoogleCloudStorageOptions GoogleCloudStorage { get; init; } = new();
}

public static class StorageProviderNames
{
    public const string Local = "Local";
    public const string S3 = "S3";
    public const string AzureBlob = "AzureBlob";
    public const string GoogleCloudStorage = "GoogleCloudStorage";
}

/// <summary>Amazon S3 or any S3-compatible service (MinIO, Ceph, NetApp StorageGRID, Wasabi).</summary>
public sealed class S3StorageOptions
{
    public string BucketName { get; init; } = string.Empty;

    /// <summary>AWS region, for example <c>eu-central-1</c>. Ignored when <see cref="ServiceUrl"/> is set and the service has no regions.</summary>
    public string Region { get; init; } = "us-east-1";

    /// <summary>Endpoint of an S3-compatible service, for example <c>http://minio:9000</c>. Leave empty for Amazon S3.</summary>
    public string ServiceUrl { get; init; } = string.Empty;

    /// <summary>Path-style URLs (<c>host/bucket/key</c>). Required by most S3-compatible services such as MinIO.</summary>
    public bool ForcePathStyle { get; init; }

    /// <summary>Access key. Leave empty to use the default AWS credential chain (instance role, environment, profile).</summary>
    public string AccessKeyId { get; init; } = string.Empty;

    public string SecretAccessKey { get; init; } = string.Empty;

    /// <summary>Create the bucket at start-up when it does not exist.</summary>
    public bool CreateBucketIfMissing { get; init; }
}

/// <summary>Azure Blob Storage (or Azurite for local testing).</summary>
public sealed class AzureBlobStorageOptions
{
    /// <summary>Full connection string. Takes precedence over <see cref="AccountUrl"/>.</summary>
    public string ConnectionString { get; init; } = string.Empty;

    /// <summary>Account URL, for example <c>https://contosoidp.blob.core.windows.net</c>. Used with managed identity / DefaultAzureCredential.</summary>
    public string AccountUrl { get; init; } = string.Empty;

    public string ContainerName { get; init; } = "boldidp-documents";

    /// <summary>Create the container at start-up when it does not exist.</summary>
    public bool CreateContainerIfMissing { get; init; }
}

/// <summary>Google Cloud Storage.</summary>
public sealed class GoogleCloudStorageOptions
{
    public string BucketName { get; init; } = string.Empty;

    /// <summary>Path to a service account key file (mount it as a Docker secret). Empty uses Application Default Credentials.</summary>
    public string CredentialsFile { get; init; } = string.Empty;

    /// <summary>Service account key JSON. Alternative to <see cref="CredentialsFile"/>.</summary>
    public string CredentialsJson { get; init; } = string.Empty;

    /// <summary>Custom API endpoint, for emulators such as fake-gcs-server (for example <c>http://fake-gcs:4443/storage/v1/</c>).</summary>
    public string BaseUri { get; init; } = string.Empty;

    /// <summary>Skip authentication. Only for emulators.</summary>
    public bool UnauthenticatedAccess { get; init; }

    /// <summary>Project used when the bucket must be created.</summary>
    public string ProjectId { get; init; } = string.Empty;

    /// <summary>Create the bucket at start-up when it does not exist (needs <see cref="ProjectId"/>).</summary>
    public bool CreateBucketIfMissing { get; init; }
}
