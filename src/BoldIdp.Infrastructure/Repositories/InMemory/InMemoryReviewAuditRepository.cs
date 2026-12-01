using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>Phase 1 append-only audit store (process-local). Exposes no update or delete.</summary>
public sealed class InMemoryReviewAuditRepository : IReviewAuditRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, ReviewAudit> _entries = new();
    private long _sequence;

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "review-audit";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(ReviewAudit);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _entries.Values.Select(entry => new BoldIdp.Infrastructure.Persistence.PersistentItem(entry.Id.ToString("D"), entry.TenantId, entry)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var entry in items.Select(item => item.Entity).OfType<ReviewAudit>())
        {
            _entries[entry.Id] = entry;
        }

        // Continue numbering after the highest stored sequence, so the order of entries stays stable across restarts.
        var highest = _entries.Values.Select(entry => entry.Sequence).DefaultIfEmpty(0L).Max();
        Interlocked.Exchange(ref _sequence, Math.Max(Interlocked.Read(ref _sequence), highest));
    }

    public Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id;
        var stored = entry with
        {
            Id = id,
            Metadata = new Dictionary<string, string>(entry.Metadata ?? new Dictionary<string, string>()),
            Sequence = Interlocked.Increment(ref _sequence)
        };

        if (!_entries.TryAdd(id, stored))
        {
            throw new InvalidOperationException($"Audit entry '{id}' already exists.");
        }

        return Task.FromResult(stored);
    }

    public Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default) =>
        GetAuditEntriesAsync(tenantId, new ReviewAuditQuery(ReviewId: reviewId), cancellationToken);

    public Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        IEnumerable<ReviewAudit> ordered = Filter(tenantId, query).OrderBy(e => e.OccurredAt).ThenBy(e => e.Sequence);
        if (query.Skip is > 0)
        {
            ordered = ordered.Skip(query.Skip.Value);
        }

        if (query.Take is { } take)
        {
            ordered = ordered.Take(take);
        }

        return Task.FromResult<IReadOnlyList<ReviewAudit>>(ordered.ToArray());
    }

    public Task<int> CountAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult(Filter(tenantId, query).Count());
    }

    private IEnumerable<ReviewAudit> Filter(Guid tenantId, ReviewAuditQuery query) => _entries.Values
        .Where(e => e.TenantId == tenantId
            && (query.ReviewId is null || e.ReviewId == query.ReviewId)
            && (query.EventType is null || string.Equals(e.EventType, query.EventType, StringComparison.Ordinal))
            && (query.UserId is null || e.UserId == query.UserId)
            && (query.FieldId is null || e.FieldId == query.FieldId)
            && (query.From is null || e.OccurredAt >= query.From)
            && (query.To is null || e.OccurredAt <= query.To));
}
