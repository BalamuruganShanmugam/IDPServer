using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

public sealed class InMemoryDeliveryRecordRepository : IDeliveryRecordRepository
{
    private readonly ConcurrentDictionary<Guid, DeliveryRecord> _records = new();

    public Task SaveAsync(DeliveryRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        _records[record.Id] = record;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<DeliveryRecord>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<DeliveryRecord>>(_records.Values.Where(r => r.ExportJobId == exportJobId).OrderBy(r => r.Attempt).ThenBy(r => r.StartedAt).ToArray());
}

public sealed class InMemoryDeliveryAttemptRepository : IDeliveryAttemptRepository
{
    private readonly object _gate = new();
    private readonly List<DeliveryAttempt> _attempts = [];

    public Task AddAsync(DeliveryAttempt attempt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_gate) _attempts.Add(attempt);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<DeliveryAttempt>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyCollection<DeliveryAttempt>>(_attempts.Where(a => a.ExportJobId == exportJobId).OrderBy(a => a.StartedAt).ThenBy(a => a.AttemptNumber).ToArray());
    }

    public Task<IReadOnlyCollection<DeliveryAttempt>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyCollection<DeliveryAttempt>>(_attempts.OrderBy(a => a.StartedAt).ThenBy(a => a.AttemptNumber).ToArray());
    }
}

public sealed class InMemoryExportEventRepository : IExportEventRepository
{
    private readonly object _gate = new();
    private readonly List<ExportEvent> _events = [];

    public Task AddAsync(ExportEvent exportEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exportEvent);
        lock (_gate) _events.Add(exportEvent);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<ExportEvent>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyCollection<ExportEvent>>(_events.Where(e => e.ExportJobId == exportJobId).ToArray());
    }
}

public sealed class InMemoryExportExecutionLock : IExportExecutionLock
{
    private readonly ConcurrentDictionary<Guid, byte> _held = new();

    public IDisposable? TryAcquire(Guid exportJobId) => _held.TryAdd(exportJobId, 0) ? new Releaser(_held, exportJobId) : null;

    private sealed class Releaser(ConcurrentDictionary<Guid, byte> held, Guid id) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) held.TryRemove(id, out _);
        }
    }
}
