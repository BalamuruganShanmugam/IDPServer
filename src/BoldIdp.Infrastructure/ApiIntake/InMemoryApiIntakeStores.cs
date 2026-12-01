using System.Collections.Concurrent;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Domain.ApiIntake;

namespace BoldIdp.Infrastructure.ApiIntake;

/// <summary>Keeps snapshots, so a source being read and one being edited are never the same object.</summary>
public sealed class InMemoryApiSourceRepository : IApiSourceRepository
{
    private readonly ConcurrentDictionary<Guid, ApiSourceSnapshot> _sources = new();

    public Task SaveAsync(ApiSource source, CancellationToken cancellationToken = default)
    {
        _sources[source.Id] = source.ToSnapshot();
        return Task.CompletedTask;
    }

    public Task<ApiSource?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(id, out var s) && s.TenantId == tenantId ? ApiSource.FromSnapshot(s) : null);

    public Task<ApiSource?> FindByPublicIdAsync(string publicId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.Values.FirstOrDefault(s => string.Equals(s.PublicId, publicId, StringComparison.Ordinal)) is { } s ? ApiSource.FromSnapshot(s) : null);

    public Task<IReadOnlyList<ApiSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ApiSource>>(_sources.Values.Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).Select(ApiSource.FromSnapshot).ToArray());

    public Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(id, out var s) && s.TenantId == tenantId && _sources.TryRemove(id, out _));
}

public sealed class InMemoryApiRequestLog : IApiRequestLog
{
    private readonly object _gate = new();
    private readonly List<ApiRequestRecord> _records = new();

    public Task AddAsync(ApiRequestRecord record, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _records.Add(record);
            var cutoff = record.OccurredOn.AddDays(-ApiIntakeRules.RequestLogDays);
            _records.RemoveAll(r => r.SourceId == record.SourceId && r.OccurredOn < cutoff);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ApiRequestRecord>> ListAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, ApiIntakeRules.MaxActivityRows);
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<ApiRequestRecord>>(_records.Where(r => r.SourceId == sourceId).OrderByDescending(r => r.OccurredOn).Take(take).ToArray());
        }
    }

    public Task<ApiSourceCounts> CountAsync(Guid sourceId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var mine = _records.Where(r => r.SourceId == sourceId).ToArray();
            return Task.FromResult(new ApiSourceCounts(
                mine.Count(r => r.ResultCode == "Accepted" && r.OccurredOn > now.AddDays(-1)),
                mine.Count(r => r.HttpStatus >= 400 && r.OccurredOn > now.AddDays(-1)),
                mine.Count(r => r.ResultCode == "Accepted" && r.OccurredOn > now.AddDays(-7)),
                mine.Where(r => r.ResultCode == "Accepted").Select(r => (DateTimeOffset?)r.OccurredOn).Max()));
        }
    }

    public Task<ApiRequestRecord?> FindAcceptedAsync(Guid sourceId, Guid documentId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_records.LastOrDefault(r => r.SourceId == sourceId && r.DocumentId == documentId && r.ResultCode == "Accepted"));
        }
    }

    public Task<ApiRequestRecord?> LastRejectedAsync(Guid sourceId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_records.Where(r => r.SourceId == sourceId && r.HttpStatus >= 400).OrderByDescending(r => r.OccurredOn).FirstOrDefault());
        }
    }

    public Task<int> SumAcceptedPagesAsync(Guid tenantId, DateTimeOffset fromInclusive, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_records.Where(r => r.TenantId == tenantId && r.ResultCode == "Accepted" && r.OccurredOn >= fromInclusive).Sum(r => r.Pages));
        }
    }
}

public sealed class InMemoryApiIdempotencyStore : IApiIdempotencyStore
{
    private readonly ConcurrentDictionary<(Guid SourceId, string Key), ApiIdempotencyEntry> _entries = new();

    public Task<ApiIdempotencyEntry?> GetAsync(Guid sourceId, string key, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Task.FromResult(_entries.TryGetValue((sourceId, key), out var e) && e.CreatedOn > now.AddDays(-ApiIntakeRules.IdempotencyDays) ? e : null);

    public Task<bool> TryAddAsync(ApiIdempotencyEntry entry, CancellationToken cancellationToken = default)
    {
        var cutoff = entry.CreatedOn.AddDays(-ApiIntakeRules.IdempotencyDays);
        foreach (var old in _entries.Where(p => p.Key.SourceId == entry.SourceId && p.Value.CreatedOn <= cutoff).Select(p => p.Key).ToList())
        {
            _entries.TryRemove(old, out _);
        }

        return Task.FromResult(_entries.TryAdd((entry.SourceId, entry.Key), entry));
    }
}
