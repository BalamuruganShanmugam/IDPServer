namespace BoldIdp.Domain.Exports;

/// <summary>
/// Export aggregate (S-009A §4). Mapping, version, destination and payload are snapshotted at creation and never change afterwards.
/// Sprint 1 is single tenant, so the job carries no tenant.
/// </summary>
public sealed class ExportJob
{
    public const int MaximumAttempts = 3;

    /// <summary><see cref="FailureReason"/> of an export that was stopped because its destination was deleted.</summary>
    public const string DestinationDeleted = "Destination was deleted";

    /// <summary><see cref="FailureReason"/> of an export that was stopped because its document was deleted.</summary>
    public const string DocumentDeleted = "Document was deleted";

    /// <summary>For the database layer only: EF Core fills every column after creating the object. Not for application code.</summary>
    private ExportJob()
    {
        CorrelationId = string.Empty;
        CreatedBy = string.Empty;
    }

    private ExportJob(Guid documentId, string correlationId, string createdBy, DateTimeOffset now, ExportStatus status)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("Document id is required.", nameof(documentId));
        Require(correlationId, nameof(correlationId));
        Id = Guid.NewGuid();
        DocumentId = documentId;
        CorrelationId = correlationId;
        Status = status;
        CreatedBy = string.IsNullOrWhiteSpace(createdBy) ? "system" : createdBy;
        CreatedOn = now;
        UpdatedOn = now;
    }

    public Guid Id { get; }
    public Guid DocumentId { get; }
    public string SchemaId { get; private set; } = string.Empty;
    public string ExportMappingId { get; private set; } = string.Empty;
    public string ExportMappingVersion { get; private set; } = string.Empty;
    public string DestinationId { get; private set; } = string.Empty;
    public string CorrelationId { get; }
    public ExportStatus Status { get; private set; }

    /// <summary>Delivery attempts made so far; Attempt 1 is the initial execution, 2 and 3 are retries.</summary>
    public int Attempts { get; private set; }

    public string PayloadSnapshot { get; private set; } = string.Empty;
    public string PayloadHash { get; private set; } = string.Empty;

    /// <summary>
    /// The destination's field mapping when the export was created: every attempt uses it, so a later rename in the schema does not reach
    /// this export. Null for exports created before 0001 (they use the destination's mapping) and for exports without a saved destination.
    /// </summary>
    public string? MappingSnapshot { get; private set; }

    /// <summary>Why the job was created as FailedPermanent (for example MappingMissing); null otherwise.</summary>
    public string? FailureReason { get; private set; }

    public string CreatedBy { get; }
    public DateTimeOffset CreatedOn { get; }
    public DateTimeOffset UpdatedOn { get; private set; }
    public DateTimeOffset? LastAttemptOn { get; private set; }

    public static ExportJob CreatePending(Guid documentId, string schemaId, string exportMappingId, string exportMappingVersion, string destinationId, string correlationId, string payloadSnapshot, string payloadHash, string createdBy, DateTimeOffset now, string? mappingSnapshot = null)
    {
        Require(schemaId, nameof(schemaId));
        Require(exportMappingId, nameof(exportMappingId));
        Require(exportMappingVersion, nameof(exportMappingVersion));
        Require(destinationId, nameof(destinationId));
        Require(payloadSnapshot, nameof(payloadSnapshot));
        Require(payloadHash, nameof(payloadHash));
        return new ExportJob(documentId, correlationId, createdBy, now, ExportStatus.Pending)
        {
            SchemaId = schemaId,
            ExportMappingId = exportMappingId,
            ExportMappingVersion = exportMappingVersion,
            DestinationId = destinationId,
            PayloadSnapshot = payloadSnapshot,
            PayloadHash = payloadHash,
            MappingSnapshot = mappingSnapshot
        };
    }

    /// <summary>Records a job that could not be prepared (mapping or destination missing, configuration invalid). Never silent (S-009A §5).</summary>
    public static ExportJob CreateFailedPermanent(Guid documentId, string? schemaId, string? exportMappingId, string? exportMappingVersion, string? destinationId, string correlationId, string failureReason, string createdBy, DateTimeOffset now)
    {
        Require(failureReason, nameof(failureReason));
        return new ExportJob(documentId, correlationId, createdBy, now, ExportStatus.FailedPermanent)
        {
            SchemaId = schemaId ?? string.Empty,
            ExportMappingId = exportMappingId ?? string.Empty,
            ExportMappingVersion = exportMappingVersion ?? string.Empty,
            DestinationId = destinationId ?? string.Empty,
            FailureReason = failureReason
        };
    }

    /// <summary>True while a manual retry has been requested but its execution has not started yet.</summary>
    public bool ManualRetryPending { get; private set; }

    /// <summary>Pending or Failed to Queued (S-009A §8B). Exported and FailedPermanent jobs are never requeued automatically.</summary>
    public void Queue(DateTimeOffset now)
    {
        if (Status is not (ExportStatus.Pending or ExportStatus.Failed)) throw Invalid(ExportStatus.Queued);
        Status = ExportStatus.Queued;
        UpdatedOn = now;
    }

    /// <summary>Queued to Exporting. Increments the attempt number: Attempt 1 is the initial execution, 2 and 3 are retries.</summary>
    public int StartExecution(DateTimeOffset now)
    {
        if (Status != ExportStatus.Queued) throw Invalid(ExportStatus.Exporting);
        Status = ExportStatus.Exporting;
        Attempts++;
        LastAttemptOn = now;
        UpdatedOn = now;
        ManualRetryPending = false;
        return Attempts;
    }

    public void MarkExported(DateTimeOffset now)
    {
        if (Status != ExportStatus.Exporting) throw Invalid(ExportStatus.Exported);
        Status = ExportStatus.Exported;
        UpdatedOn = now;
    }

    /// <summary>Exporting to Failed; Failed to FailedPermanent once the attempt limit is reached. Returns the resulting status.</summary>
    public ExportStatus MarkFailed(DateTimeOffset now, string failureReason)
    {
        if (Status != ExportStatus.Exporting) throw Invalid(ExportStatus.Failed);
        Require(failureReason, nameof(failureReason));
        Status = ExportStatus.Failed;
        FailureReason = failureReason;
        UpdatedOn = now;
        if (Attempts >= MaximumAttempts) Status = ExportStatus.FailedPermanent;
        return Status;
    }

    /// <summary>
    /// Scheduler recovery: a job stuck in Exporting goes back to Queued (S-009A §31). The interrupted attempt stays counted, so a job that
    /// already used its last attempt becomes FailedPermanent instead of running a fourth time. Returns the resulting status.
    /// </summary>
    public ExportStatus RecoverStuck(DateTimeOffset now)
    {
        if (Status != ExportStatus.Exporting) throw Invalid(ExportStatus.Queued);
        if (Attempts >= MaximumAttempts)
        {
            Status = ExportStatus.FailedPermanent;
            FailureReason = "ExecutionInterrupted";
        }
        else
        {
            Status = ExportStatus.Queued;
        }

        UpdatedOn = now;
        return Status;
    }

    /// <summary>Not delivered and not being sent: the scheduler would still send it.</summary>
    public bool IsWaiting => Status is ExportStatus.Pending or ExportStatus.Queued or ExportStatus.Failed;

    /// <summary>A waiting export whose destination was deleted ends here, without using an attempt.</summary>
    public void StopDestinationDeleted(DateTimeOffset now) => Stop(DestinationDeleted, now);

    /// <summary>A waiting export whose document was deleted ends here, without using an attempt.</summary>
    public void StopDocumentDeleted(DateTimeOffset now) => Stop(DocumentDeleted, now);

    private void Stop(string reason, DateTimeOffset now)
    {
        if (!IsWaiting) throw Invalid(ExportStatus.FailedPermanent);
        Status = ExportStatus.FailedPermanent;
        FailureReason = reason;
        ManualRetryPending = false;
        UpdatedOn = now;
    }

    /// <summary>Explicit manual retry (S-009A §30): FailedPermanent to Queued only. Does not reset the job or its attempt count.</summary>
    public void ManualRetry(DateTimeOffset now)
    {
        if (Status != ExportStatus.FailedPermanent) throw Invalid(ExportStatus.Queued);
        if (string.IsNullOrEmpty(PayloadSnapshot)) throw new ExportStateException("The export has no payload snapshot and cannot be retried; repair the mapping and a new export must be created.");
        Status = ExportStatus.Queued;
        ManualRetryPending = true;
        UpdatedOn = now;
    }

    /// <summary>Replaces the saved mapping: the first one of an older export, or a corrected one before a retry. Not for a delivered export.</summary>
    public void SetMapping(string mapping)
    {
        Require(mapping, nameof(mapping));
        if (Status == ExportStatus.Exported) throw new ExportStateException($"Export job {Id} is delivered; its mapping cannot change.");
        MappingSnapshot = mapping;
    }

    private ExportStateException Invalid(ExportStatus target) => new($"Export job {Id} cannot move from {Status} to {target}.");

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"{name} is required.", name);
    }
}

/// <summary>An export state transition that S-009A §8B does not allow.</summary>
public sealed class ExportStateException(string message) : InvalidOperationException(message);
