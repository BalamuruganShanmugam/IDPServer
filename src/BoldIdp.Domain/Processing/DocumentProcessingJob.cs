namespace BoldIdp.Domain.Processing;

public sealed class DocumentProcessingJob
{
    public Guid JobId { get; set; } = Guid.NewGuid();

    public Guid DocumentId { get; set; }

    public string Status { get; set; } = "Queued";

    public string CurrentStage { get; set; } = "OCRProcessing";

    public int Progress { get; set; }

    /// <summary>How many times a worker has started this job. Saved before the work begins, so a run that takes the server down is counted too.</summary>
    public int AttemptCount { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
