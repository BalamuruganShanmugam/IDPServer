using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BoldIdp.Application.Processing;

/// <summary>
/// What the background processing worker has been doing, for diagnostics and the readiness endpoint (IDP-BG-001, IDP-OP-001). One instance is shared
/// by the worker, which writes it, and the health check, which reads it, so every member is safe to call from different threads.
/// </summary>
public sealed class ProcessingWorkerState
{
    /// <summary>After this many unexpected failures in a row the worker is reported as Degraded.</summary>
    public const int DegradedAfterConsecutiveFailures = 3;

    private readonly object _gate = new();
    private bool _running;
    private bool _everStarted;
    private int _consecutiveFailures;
    private int _handled;
    private int _unexpectedFailures;
    private int _recovered;
    private DateTimeOffset? _lastHandledAtUtc;
    private DateTimeOffset? _lastFailureAtUtc;
    private string? _lastFailure;

    public void MarkStarted()
    {
        lock (_gate)
        {
            _running = true;
            _everStarted = true;
        }
    }

    public void MarkStopped()
    {
        lock (_gate) _running = false;
    }

    public void RecordJobHandled()
    {
        lock (_gate)
        {
            _handled++;
            _consecutiveFailures = 0;
            _lastHandledAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void RecordUnexpectedFailure(Exception exception)
    {
        lock (_gate)
        {
            _unexpectedFailures++;
            _consecutiveFailures++;
            _lastFailureAtUtc = DateTimeOffset.UtcNow;
            _lastFailure = $"{exception.GetType().Name}: {exception.Message}";
        }
    }

    public void RecordRecovery(int recoveredJobs)
    {
        lock (_gate) _recovered += recoveredJobs;
    }

    public ProcessingWorkerSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ProcessingWorkerSnapshot(_running, _everStarted, _consecutiveFailures, _handled, _unexpectedFailures, _recovered, _lastHandledAtUtc, _lastFailureAtUtc, _lastFailure);
        }
    }
}

public sealed record ProcessingWorkerSnapshot(
    bool Running,
    bool EverStarted,
    int ConsecutiveUnexpectedFailures,
    int JobsHandled,
    int UnexpectedFailures,
    int RecoveredJobs,
    DateTimeOffset? LastJobHandledAtUtc,
    DateTimeOffset? LastFailureAtUtc,
    string? LastFailure);

/// <summary>Readiness: Unhealthy if the worker started and then stopped (nothing would be processed), Degraded after repeated unexpected failures.</summary>
public sealed class ProcessingWorkerHealthCheck : IHealthCheck
{
    private readonly ProcessingWorkerState _state;

    public ProcessingWorkerHealthCheck(ProcessingWorkerState state) => _state = state;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var snapshot = _state.Snapshot();
        var data = new Dictionary<string, object>
        {
            ["jobsHandled"] = snapshot.JobsHandled,
            ["unexpectedFailures"] = snapshot.UnexpectedFailures,
            ["consecutiveUnexpectedFailures"] = snapshot.ConsecutiveUnexpectedFailures,
            ["recoveredJobs"] = snapshot.RecoveredJobs
        };
        if (snapshot.LastJobHandledAtUtc is { } handled) data["lastJobHandledAtUtc"] = handled;
        if (snapshot.LastFailure is { } failure) data["lastFailure"] = failure;

        if (snapshot.EverStarted && !snapshot.Running)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("The document processing worker has stopped; queued documents will not be processed.", data: data));
        }

        if (snapshot.ConsecutiveUnexpectedFailures >= ProcessingWorkerState.DegradedAfterConsecutiveFailures)
        {
            return Task.FromResult(HealthCheckResult.Degraded($"The document processing worker has had {snapshot.ConsecutiveUnexpectedFailures} unexpected failures in a row.", data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy(snapshot.Running ? "The document processing worker is running." : "The document processing worker has not started yet.", data: data));
    }
}
