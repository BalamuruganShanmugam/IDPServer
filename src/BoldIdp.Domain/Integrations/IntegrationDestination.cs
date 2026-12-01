namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Represents a configured destination integration (where approved documents go).
/// Aggregate root for destination-specific concerns: delivery rules, credential management, retry policy.
/// </summary>
public sealed class IntegrationDestination
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TenantId { get; set; }

    /// <summary>
    /// User-facing name (e.g., "SAP Purchase Orders", "S3 Archive")
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Type of destination (SharePoint, SAP, S3, REST Webhook, Salesforce)
    /// </summary>
    public IntegrationDestinationType DestinationType { get; set; }

    /// <summary>
    /// Current status: Draft → Configured → Tested → Active
    /// </summary>
    public IntegrationConfigStatus Status { get; set; } = IntegrationConfigStatus.Draft;

    /// <summary>
    /// Authentication method
    /// </summary>
    public AuthenticationMethod AuthMethod { get; set; }

    /// <summary>
    /// How credentials are stored
    /// </summary>
    public CredentialReference CredentialRef { get; set; }

    /// <summary>
    /// Environment variable or secret store reference
    /// </summary>
    public string CredentialPath { get; set; } = string.Empty;

    /// <summary>
    /// Destination-specific configuration as JSON
    /// SharePoint: { "siteUrl", "folderPath", "overwrite" }
    /// SAP: { "system", "rfcDestination", "tableName", "fieldMapping" }
    /// S3: { "bucket", "prefix", "region", "acl" }
    /// REST: { "endpoint", "method", "headers", "bodyTemplate", "retryPolicy" }
    /// Salesforce: { "instance", "objectType", "fieldMapping" }
    /// </summary>
    public string ConfigurationJson { get; set; } = "{}";

    /// <summary>
    /// When documents are delivered to this destination
    /// </summary>
    public DeliveryMode DeliveryMode { get; set; } = DeliveryMode.Manual;

    /// <summary>
    /// Last successful connection test
    /// </summary>
    public ConnectionTestResult LastTestResult { get; set; } = ConnectionTestResult.NotTested;

    /// <summary>
    /// When the connection was last tested
    /// </summary>
    public DateTimeOffset? LastTestedAtUtc { get; set; }

    /// <summary>
    /// Last delivery attempt timestamp
    /// </summary>
    public DateTimeOffset? LastDeliveryAtUtc { get; set; }

    /// <summary>
    /// Count of documents successfully delivered
    /// </summary>
    public long TotalDocumentsDelivered { get; set; }

    /// <summary>
    /// Count of documents that failed delivery
    /// </summary>
    public long TotalDeliveryFailures { get; set; }

    /// <summary>
    /// Free-form description
    /// </summary>
    public string Notes { get; set; } = string.Empty;

    /// <summary>
    /// Enable or disable delivery without deleting configuration
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Audit: creator
    /// </summary>
    public string CreatedBy { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Audit: last modifier
    /// </summary>
    public string UpdatedBy { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Version for optimistic concurrency
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Related delivery jobs
    /// </summary>
    public ICollection<IntegrationDeliveryJob> DeliveryJobs { get; set; } = new List<IntegrationDeliveryJob>();
}
