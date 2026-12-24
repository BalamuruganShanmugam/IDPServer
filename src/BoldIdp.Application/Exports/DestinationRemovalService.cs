using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.Exports;

/// <summary>
/// Deletes a saved destination and stops the exports that wait for it, so they are never sent anywhere else. An export that is being
/// sent at that moment finishes; if it fails, <see cref="ExportExecutor"/> stops it instead of trying again.
/// </summary>
public sealed class DestinationRemovalService
{
    private readonly IIntegrationDestinationRepository _destinations;
    private readonly IExportJobRepository _jobs;
    private readonly IExportEventRepository _events;
    private readonly IExportExecutionLock _lock;
    private readonly TimeProvider _time;

    public DestinationRemovalService(IIntegrationDestinationRepository destinations, IExportJobRepository jobs, IExportEventRepository events, IExportExecutionLock executionLock, TimeProvider? time = null)
    {
        _destinations = destinations;
        _jobs = jobs;
        _events = events;
        _lock = executionLock;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>How many exports would stop if the destination were deleted now.</summary>
    public async Task<int> CountWaitingAsync(Guid destinationId, CancellationToken cancellationToken = default) =>
        (await _jobs.UnfinishedAsync(destinationId.ToString(), cancellationToken)).Count(job => job.IsWaiting);

    /// <summary>Returns the number of exports that were stopped.</summary>
    public async Task<int> DeleteAsync(Guid destinationId, CancellationToken cancellationToken = default)
    {
        // Deleted first: an export created or started from now on finds no destination and stops by itself.
        await _destinations.DeleteAsync(destinationId, ExportExecutor.DefaultTenantId, cancellationToken);
        var stopped = 0;
        foreach (var candidate in (await _jobs.UnfinishedAsync(destinationId.ToString(), cancellationToken)).Where(job => job.IsWaiting))
        {
            using var held = _lock.TryAcquire(candidate.Id);
            if (held is null || await _jobs.GetAsync(candidate.Id, cancellationToken) is not { IsWaiting: true } job) continue; // being sent now
            await StopAsync(_jobs, _events, job, _time.GetUtcNow(), cancellationToken);
            stopped++;
        }

        return stopped;
    }

    internal static async Task StopAsync(IExportJobRepository jobs, IExportEventRepository events, ExportJob job, DateTimeOffset now, CancellationToken cancellationToken)
    {
        job.StopDestinationDeleted(now);
        await jobs.SaveAsync(job, cancellationToken);
        await events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.MarkedPermanentFailure, job.CorrelationId, now, ExportJob.DestinationDeleted), cancellationToken);
    }

    /// <summary>The export was for a saved destination that does not exist any more. False for an export to a schema's own API address.</summary>
    internal static async Task<bool> IsDeletedAsync(IIntegrationDestinationRepository? destinations, string destinationId, CancellationToken cancellationToken) =>
        destinations is not null && Guid.TryParse(destinationId, out var id) && await destinations.GetByIdAsync(id, ExportExecutor.DefaultTenantId, cancellationToken) is null;
}
