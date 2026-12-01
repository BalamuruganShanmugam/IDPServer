using System.Collections.Concurrent;
using BoldIdp.Application.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class InMemoryAdminAuditEventRepository : IAdminAuditEventRepository
{
    private const int MaxEntries = 10_000;
    private readonly ConcurrentQueue<(long Sequence, AdminAuditEvent Event)> _items = new();
    private long _sequence;

    public Task AddAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        _items.Enqueue((Interlocked.Increment(ref _sequence), auditEvent));
        while (_items.Count > MaxEntries && _items.TryDequeue(out _))
        {
        }

        return Task.CompletedTask;
    }

    public Task<(IReadOnlyList<AdminAuditEvent> Items, int Total)> ListAsync(Guid tenantId, string? category, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var matching = _items
            .Where(e => e.Event.TenantId == tenantId && (category is null || e.Event.Category == category))
            .OrderByDescending(e => e.Event.OccurredOn)
            .ThenByDescending(e => e.Sequence)
            .Select(e => e.Event)
            .ToArray();
        IReadOnlyList<AdminAuditEvent> items = matching.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return Task.FromResult((items, matching.Length));
    }
}
