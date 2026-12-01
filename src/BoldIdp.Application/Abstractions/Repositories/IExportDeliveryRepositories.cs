using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Abstractions.Repositories;

public interface IDeliveryRecordRepository
{
    Task SaveAsync(DeliveryRecord record, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<DeliveryRecord>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default);
}

/// <summary>Append-only: there is deliberately no update or delete.</summary>
public interface IDeliveryAttemptRepository
{
    Task AddAsync(DeliveryAttempt attempt, CancellationToken cancellationToken = default);

    /// <summary>Chronological order.</summary>
    Task<IReadOnlyCollection<DeliveryAttempt>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default);

    /// <summary>Read-only listing for monitoring; chronological order.</summary>
    Task<IReadOnlyCollection<DeliveryAttempt>> GetAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>Append-only export lifecycle events.</summary>
public interface IExportEventRepository
{
    Task AddAsync(ExportEvent exportEvent, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportEvent>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default);
}

/// <summary>Per-job execution lock so a job is processed once at a time (S-009A §31). In-process only in Sprint 1.</summary>
public interface IExportExecutionLock
{
    /// <summary>Returns null when another executor already holds the job; dispose the result to release.</summary>
    IDisposable? TryAcquire(Guid exportJobId);
}
