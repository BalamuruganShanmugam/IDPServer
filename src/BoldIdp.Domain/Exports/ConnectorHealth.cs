namespace BoldIdp.Domain.Exports;

/// <summary>Health states of S-009A §11.</summary>
public enum ConnectorHealthStatus
{
    Healthy = 0,
    Warning = 1,
    Offline = 2
}

/// <summary>Computed health of one connector type (S-009A §11). Never persisted; derived from delivery attempts.</summary>
public sealed record ConnectorHealth(Guid Id, string ConnectorType, ConnectorHealthStatus Status, DateTimeOffset? LastSuccess, DateTimeOffset? LastFailure);

/// <summary>Export counters of S-009A §11.</summary>
public sealed record ExportMetrics(
    int ExportCount,
    int SuccessCount,
    int FailureCount,
    int RetryCount,
    double SuccessRate,
    double AverageDeliveryDurationMs,
    DateTimeOffset? LastSuccess,
    DateTimeOffset? LastFailure);
