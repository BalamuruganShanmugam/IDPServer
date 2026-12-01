namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Represents a scheduled or on-demand document sync from a source.
/// Tracks ingestion status, error details, and document tracking.
/// </summary>
public sealed class IntegrationSyncJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TenantId { get; set; }

    /// <summary>
    /// Which source this sync came from
    /// </summary>
    public Guid IntegrationSourceId { get; set; }

    public IntegrationSource IntegrationSource { get; set; } = null!;

    /// <summary>
    /// Manual (user-triggered), Scheduled, or WebhookTriggered
    /// </summary>
    public string SyncTrigger { get; set; } = "Manual";

    /// <summary>
    /// Status: Queued, Running, Completed, Failed, PartiallyFailed, Cancelled
    /// </summary>
    public string Status { get; set; } = "Queued";

    /// <summary>
    /// When the sync job was created
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When the sync actually started
    /// </summary>
    public DateTimeOffset? StartedAtUtc { get; set; }

    /// <summary>
    /// When the sync completed (success or failure)
    /// </summary>
    public DateTimeOffset? CompletedAtUtc { get; set; }

    /// <summary>
    /// Number of documents processed
    /// </summary>
    public int DocumentsProcessed { get; set; }

    /// <summary>
    /// Number of documents successfully ingested
    /// </summary>
    public int DocumentsSucceeded { get; set; }

    /// <summary>
    /// Number of documents that failed
    /// </summary>
    public int DocumentsFailed { get; set; }

    /// <summary>
    /// Number of documents skipped (e.g., already ingested)
    /// </summary>
    public int DocumentsSkipped { get; set; }

    /// <summary>
    /// If sync failed, the error message
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Stack trace for debugging
    /// </summary>
    public string? ErrorStackTrace { get; set; }

    /// <summary>
    /// Sync-specific metadata (last cursor, page token, etc.)
    /// JSON: { "lastModifiedCursor", "pageToken", "nextSyncTime" }
    /// </summary>
    public string MetadataJson { get; set; } = "{}";

    /// <summary>
    /// Individual item results if available (for tracking per-file status)
    /// JSON array of { "fileName", "size", "status", "error" }
    /// </summary>
    public string? ItemResultsJson { get; set; }

    /// <summary>
    /// Version for optimistic concurrency
    /// </summary>
    public int Version { get; set; }
}
