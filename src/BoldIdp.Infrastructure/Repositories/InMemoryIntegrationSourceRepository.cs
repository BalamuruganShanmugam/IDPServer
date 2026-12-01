using System.Collections.Concurrent;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Infrastructure.Repositories;

/// <summary>
/// In-memory implementation of IntegrationSource repository.
/// For Phase 1 placeholder; will be replaced by EF Core / PostgreSQL in future.
/// </summary>
public sealed class InMemoryIntegrationSourceRepository : IIntegrationSourceRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, IntegrationSource> _sources = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "integration-source";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(IntegrationSource);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _sources.Values.Select(source => new BoldIdp.Infrastructure.Persistence.PersistentItem(source.Id.ToString("D"), source.TenantId, source)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var source in items.Select(item => item.Entity).OfType<IntegrationSource>())
        {
            _sources[source.Id] = source;
        }
    }

    public Task<IntegrationSource?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (_sources.TryGetValue(id, out var source) && source.TenantId == tenantId)
        {
            return Task.FromResult<IntegrationSource?>(source);
        }
        return Task.FromResult<IntegrationSource?>(null);
    }

    public Task<IEnumerable<IntegrationSource>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var results = _sources.Values
            .Where(s => s.TenantId == tenantId)
            .OrderByDescending(s => s.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationSource>>(results);
    }

    public Task<IEnumerable<IntegrationSource>> GetByTypeAsync(Guid tenantId, IntegrationSourceType sourceType, CancellationToken ct = default)
    {
        var results = _sources.Values
            .Where(s => s.TenantId == tenantId && s.SourceType == sourceType)
            .OrderByDescending(s => s.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationSource>>(results);
    }

    public Task<IEnumerable<IntegrationSource>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        var results = _sources.Values
            .Where(s => s.TenantId == tenantId && s.IsEnabled && s.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(s => s.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationSource>>(results);
    }

    public Task<IntegrationSource> CreateAsync(IntegrationSource source, CancellationToken ct = default)
    {
        if (source.Id == Guid.Empty)
        {
            source.Id = Guid.NewGuid();
        }
        source.CreatedAtUtc = DateTimeOffset.UtcNow;
        source.UpdatedAtUtc = DateTimeOffset.UtcNow;
        source.Version = 1;

        if (!_sources.TryAdd(source.Id, source))
        {
            throw new InvalidOperationException($"Source with ID {source.Id} already exists.");
        }

        return Task.FromResult(source);
    }

    public Task<IntegrationSource> UpdateAsync(IntegrationSource source, CancellationToken ct = default)
    {
        if (!_sources.TryGetValue(source.Id, out var existing))
        {
            throw new KeyNotFoundException($"Source with ID {source.Id} not found.");
        }

        if (existing.Version != source.Version)
        {
            throw new InvalidOperationException("Concurrency conflict: source has been modified.");
        }

        source.UpdatedAtUtc = DateTimeOffset.UtcNow;
        source.Version += 1;

        _sources[source.Id] = source;
        return Task.FromResult(source);
    }

    public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (!_sources.TryGetValue(id, out var source) || source.TenantId != tenantId)
        {
            throw new KeyNotFoundException($"Source with ID {id} not found for tenant {tenantId}.");
        }

        _sources.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        var exists = _sources.Values.Any(s =>
            s.TenantId == tenantId &&
            s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            (excludeId == null || s.Id != excludeId));
        return Task.FromResult(exists);
    }
}
