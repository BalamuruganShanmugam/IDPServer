using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Exports;

public sealed record ExportMonitoringSnapshot(ConnectorHealth Health, ExportMetrics Metrics);

/// <summary>
/// Connector health and export metrics (S-009A §11), computed from the export store and delivery attempts. Health rule over the most
/// recent attempts: three or more consecutive failures is Offline; one or two consecutive failures, or any failure among the last five, is Warning; otherwise Healthy.
/// </summary>
public sealed class ExportMonitor
{
    public const string RestConnectorType = "RestApi";
    public const int OfflineAfterConsecutiveFailures = 3;
    public const int RecentWindow = 5;
    public static readonly Guid RestConnectorId = new("5f0b6c1e-9a2d-4c37-8e14-3b7a2d9c4e61");

    private readonly IExportJobRepository _jobs;
    private readonly IDeliveryAttemptRepository _attempts;

    public ExportMonitor(IExportJobRepository jobs, IDeliveryAttemptRepository attempts)
    {
        _jobs = jobs;
        _attempts = attempts;
    }

    public async Task<ExportMonitoringSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        var jobCounts = await _jobs.CountByStatusAsync(cancellationToken);
        var attempts = (await _attempts.GetAllAsync(cancellationToken)).OrderBy(a => a.CompletedAt).ToList();

        var succeeded = attempts.Where(a => a.Result == "Succeeded").ToList();
        var failed = attempts.Where(a => a.Result != "Succeeded").ToList();
        DateTimeOffset? lastSuccess = succeeded.Count == 0 ? null : succeeded[^1].CompletedAt;
        DateTimeOffset? lastFailure = failed.Count == 0 ? null : failed[^1].CompletedAt;

        var exported = jobCounts.GetValueOrDefault(ExportStatus.Exported);
        var failedPermanent = jobCounts.GetValueOrDefault(ExportStatus.FailedPermanent);
        var finished = exported + failedPermanent;
        var metrics = new ExportMetrics(
            jobCounts.Values.Sum(),
            exported,
            failedPermanent,
            attempts.Count(a => a.AttemptNumber > 1),
            finished == 0 ? 0 : Math.Round((double)exported / finished, 4),
            attempts.Count == 0 ? 0 : Math.Round(attempts.Average(a => a.Duration.TotalMilliseconds), 2),
            lastSuccess,
            lastFailure);

        return new ExportMonitoringSnapshot(new ConnectorHealth(RestConnectorId, RestConnectorType, Evaluate(attempts), lastSuccess, lastFailure), metrics);
    }

    public static ConnectorHealthStatus Evaluate(IReadOnlyList<DeliveryAttempt> chronologicalAttempts)
    {
        var trailing = 0;
        for (var i = chronologicalAttempts.Count - 1; i >= 0 && chronologicalAttempts[i].Result != "Succeeded"; i--) trailing++;
        if (trailing >= OfflineAfterConsecutiveFailures) return ConnectorHealthStatus.Offline;
        if (trailing > 0) return ConnectorHealthStatus.Warning;
        return chronologicalAttempts.TakeLast(RecentWindow).Any(a => a.Result != "Succeeded") ? ConnectorHealthStatus.Warning : ConnectorHealthStatus.Healthy;
    }
}
