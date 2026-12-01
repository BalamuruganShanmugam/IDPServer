namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Represents a configured source integration (where documents come from).
/// Aggregate root for source-specific concerns: credential management, sync scheduling, validation.
/// </summary>
public sealed class IntegrationSource
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TenantId { get; set; }

    /// <summary>
    /// User-facing name (e.g., "Main SharePoint Site")
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Type of source (SharePoint, OneDrive, S3, etc.)
    /// </summary>
    public IntegrationSourceType SourceType { get; set; }

    /// <summary>
    /// Current status: Draft → Configured → Tested → Active
    /// </summary>
    public IntegrationConfigStatus Status { get; set; } = IntegrationConfigStatus.Draft;

    /// <summary>
    /// Authentication method (OAuth2, ApiKey, ServiceAccount, etc.)
    /// </summary>
    public AuthenticationMethod AuthMethod { get; set; }

    /// <summary>
    /// How credentials are stored (EnvironmentVariable preferred)
    /// </summary>
    public CredentialReference CredentialRef { get; set; }

    /// <summary>
    /// Environment variable name OR reference to secret store (never inline secret!)
    /// Example: "SHAREPOINT_OAUTH_TOKEN" or "vault://my-vault/sharepoint-credential"
    /// </summary>
    public string CredentialPath { get; set; } = string.Empty;

    /// <summary>
    /// Configuration parameters as JSON (source-specific settings)
    /// SharePoint: { "siteUrl", "folderPath", "incremental", "syncFrequency" }
    /// S3: { "bucket", "prefix", "region", "encryption" }
    /// SFTP: { "host", "port", "username", "keyPath", "hostKeyFingerprint" }
    /// Webhook: { "callbackUrl", "secretKey", "events" }
    /// etc.
    /// </summary>
    public string ConfigurationJson { get; set; } = "{}";

    /// <summary>
    /// Last successful connection test
    /// </summary>
    public ConnectionTestResult LastTestResult { get; set; } = ConnectionTestResult.NotTested;

    /// <summary>
    /// When the connection was last tested
    /// </summary>
    public DateTimeOffset? LastTestedAtUtc { get; set; }

    /// <summary>
    /// Timestamp of most recent sync (for scheduled sources)
    /// </summary>
    public DateTimeOffset? LastSyncAtUtc { get; set; }

    /// <summary>
    /// Count of documents ingested from this source
    /// </summary>
    public long TotalDocumentsIngested { get; set; }

    /// <summary>
    /// Free-form description for operators
    /// </summary>
    public string Notes { get; set; } = string.Empty;

    /// <summary>
    /// Enable or disable this source without deleting it
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Audit: who created this
    /// </summary>
    public string CreatedBy { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Audit: who last modified
    /// </summary>
    public string UpdatedBy { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Version for optimistic concurrency
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Related sync jobs (for scheduled sources)
    /// </summary>
    public ICollection<IntegrationSyncJob> SyncJobs { get; set; } = new List<IntegrationSyncJob>();
}
