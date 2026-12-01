namespace BoldIdp.Domain.Exports;

public enum DeliveryStatus
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3
}

/// <summary>One delivery per attempt (S-009A §8). Carries the ExportJob's CorrelationId.</summary>
public sealed class DeliveryRecord
{
    /// <summary>For the database layer only: EF Core fills every column after creating the object. Not for application code.</summary>
    private DeliveryRecord()
    {
        DestinationId = string.Empty;
        CorrelationId = string.Empty;
    }

    public DeliveryRecord(Guid exportJobId, string destinationId, int attempt, string correlationId, DateTimeOffset startedAt)
    {
        if (string.IsNullOrWhiteSpace(correlationId)) throw new ArgumentException("CorrelationId is required.", nameof(correlationId));
        Id = Guid.NewGuid();
        ExportJobId = exportJobId;
        DestinationId = destinationId;
        Attempt = attempt;
        CorrelationId = correlationId;
        StartedAt = startedAt;
        Status = DeliveryStatus.Running;
    }

    public Guid Id { get; }
    public Guid ExportJobId { get; }
    public string DestinationId { get; }
    public int Attempt { get; }
    public string CorrelationId { get; }
    public DeliveryStatus Status { get; private set; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public TimeSpan Duration { get; private set; }
    public string? FailureCode { get; private set; }
    public string? ErrorMessage { get; private set; }
    public bool IsFinalFailure { get; private set; }

    public void Succeed(DateTimeOffset now)
    {
        Status = DeliveryStatus.Succeeded;
        Complete(now);
    }

    public void Fail(DateTimeOffset now, string failureCode, string errorMessage, bool isFinal)
    {
        Status = DeliveryStatus.Failed;
        FailureCode = failureCode;
        ErrorMessage = errorMessage;
        IsFinalFailure = isFinal;
        Complete(now);
    }

    private void Complete(DateTimeOffset now)
    {
        CompletedAt = now;
        Duration = now - StartedAt;
    }
}

/// <summary>Immutable history of one execution (S-009A §25). Never updated or overwritten.</summary>
public sealed record DeliveryAttempt(
    Guid Id,
    Guid ExportJobId,
    Guid DeliveryRecordId,
    int AttemptNumber,
    string CorrelationId,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    TimeSpan Duration,
    string RequestPayload,
    string ResponsePayload,
    string ResponseCode,
    string Result,
    string? FailureReason);

/// <summary>Lifecycle event of an export (ExportQueued, ExportStarted, ExportManualRetryRequested, ...). Append-only; Phase 5 exposes it as history.</summary>
public sealed record ExportEvent(Guid Id, Guid ExportJobId, string EventType, string CorrelationId, DateTimeOffset OccurredAt, string? Detail = null);

public static class ExportEventTypes
{
    public const string Queued = "ExportQueued";
    public const string Started = "ExportStarted";
    public const string Succeeded = "ExportSucceeded";
    public const string Failed = "ExportFailed";
    public const string MarkedPermanentFailure = "ExportMarkedPermanentFailure";
    public const string ManualRetryRequested = "ExportManualRetryRequested";
    public const string ManualRetryStarted = "ExportManualRetryStarted";
}
