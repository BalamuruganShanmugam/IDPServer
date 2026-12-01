using System.Collections.Concurrent;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// In-memory run history and dedupe keys, like the other integration repositories in this phase.
/// Lost on restart; the mailbox itself (read flag, moved folder) is the durable record of what was imported.
/// </summary>
public sealed class InMemoryEmailIntakeRunStore : IEmailIntakeRunStore
{
    private const int MaxRunsPerSource = 200;
    private const int MaxKeysPerSource = 20000;

    private readonly ConcurrentDictionary<Guid, LinkedList<IntegrationSyncJob>> _runs = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> _handled = new();
    private readonly ConcurrentDictionary<Guid, byte> _running = new();
    private readonly ConcurrentDictionary<Guid, byte> _requested = new();
    private readonly SemaphoreSlim _signal = new(0);

    public Task SaveRunAsync(IntegrationSyncJob run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        var list = _runs.GetOrAdd(run.IntegrationSourceId, _ => new LinkedList<IntegrationSyncJob>());
        lock (list)
        {
            list.AddFirst(run);
            while (list.Count > MaxRunsPerSource)
            {
                list.RemoveLast();
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IntegrationSyncJob>> GetRunsAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default)
    {
        if (!_runs.TryGetValue(sourceId, out var list))
        {
            return Task.FromResult<IReadOnlyList<IntegrationSyncJob>>([]);
        }

        lock (list)
        {
            IReadOnlyList<IntegrationSyncJob> snapshot = list.Take(Math.Clamp(limit, 1, MaxRunsPerSource)).ToArray();
            return Task.FromResult(snapshot);
        }
    }

    public Task<bool> IsHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(_handled.TryGetValue(sourceId, out var keys) && keys.ContainsKey(dedupeKey));

    public Task MarkHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default)
    {
        var keys = _handled.GetOrAdd(sourceId, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
        if (keys.Count >= MaxKeysPerSource)
        {
            keys.Clear();
        }

        keys.TryAdd(dedupeKey, 0);
        return Task.CompletedTask;
    }

    public bool TryBeginRun(Guid sourceId) => _running.TryAdd(sourceId, 0);

    public void EndRun(Guid sourceId) => _running.TryRemove(sourceId, out _);

    public void RequestRun(Guid sourceId)
    {
        _requested.TryAdd(sourceId, 0);
        _signal.Release();
    }

    public IReadOnlyCollection<Guid> TakeRequestedRuns()
    {
        var taken = new List<Guid>();
        foreach (var id in _requested.Keys)
        {
            if (_requested.TryRemove(id, out _))
            {
                taken.Add(id);
            }
        }

        return taken;
    }

    public async Task WaitForRequestAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        await _signal.WaitAsync(timeout, cancellationToken);

        // Drain extra signals so several clicks lead to one pass.
        while (_signal.CurrentCount > 0 && _signal.Wait(0))
        {
        }
    }
}
