namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Represents a delivery of an approved document(s) to a destination.
/// Tracks delivery attempts, retries, and final outcome.
/// </summary>
public sealed class IntegrationDeliveryJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TenantId { get; set; }

    /// <summary>
    /// Which destination this delivery is going to
    /// </summary>
    public Guid IntegrationDestinationId { get; set; }

    public IntegrationDestination IntegrationDestination { get; set; } = null!;

    /// <summary>
    /// Which document(s) are being delivered
    /// JSON array of document IDs: ["docid1", "docid2"]
    /// </summary>
    public string DocumentIdsJson { get; set; } = "[]";

    /// <summary>
    /// Which review triggered this delivery (if applicable)
    /// </summary>
    public Guid? ReviewId { get; set; }

    /// <summary>
    /// Status: Queued, Running, Delivered, Failed, PartiallyFailed, Retrying
    /// </summary>
    public string Status { get; set; } = "Queued";

    /// <summary>
    /// How many times has this been retried
    /// </summary>
    public int RetryAttempt { get; set; }

    /// <summary>
    /// Maximum retries allowed
    /// </summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// When created (user-triggered or auto-triggered on approval)
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When delivery actually started
    /// </summary>
    public DateTimeOffset? StartedAtUtc { get; set; }

    /// <summary>
    /// When delivery completed
    /// </summary>
    public DateTimeOffset? CompletedAtUtc { get; set; }

    /// <summary>
    /// External delivery reference (from destination system)
    /// E.g., SharePoint itemId, SAP document key, S3 object key, etc.
    /// </summary>
    public string? ExternalReference { get; set; }

    /// <summary>
    /// HTTP status code from delivery attempt (if applicable)
    /// </summary>
    public int? HttpStatusCode { get; set; }

    /// <summary>
    /// Error message if delivery failed
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Stack trace for debugging
    /// </summary>
    public string? ErrorStackTrace { get; set; }

    /// <summary>
    /// Response body from destination (truncated if large)
    /// </summary>
    public string? ResponseBody { get; set; }

    /// <summary>
    /// Delivery-specific metadata as JSON
    /// { "fileSize", "duration", "bandwidth", "checksum" }
    /// </summary>
    public string MetadataJson { get; set; } = "{}";

    /// <summary>
    /// When to retry (auto-calculated on failure)
    /// </summary>
    public DateTimeOffset? RetryAfterUtc { get; set; }

    /// <summary>
    /// Version for optimistic concurrency
    /// </summary>
    public int Version { get; set; }
}
