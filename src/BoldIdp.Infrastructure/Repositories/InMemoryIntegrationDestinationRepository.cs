using System.Collections.Concurrent;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Infrastructure.Repositories;

/// <summary>
/// In-memory implementation of IntegrationDestination repository.
/// For Phase 1 placeholder; will be replaced by EF Core / PostgreSQL in future.
/// </summary>
public sealed class InMemoryIntegrationDestinationRepository : IIntegrationDestinationRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, IntegrationDestination> _destinations = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "integration-destination";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(IntegrationDestination);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _destinations.Values.Select(destination => new BoldIdp.Infrastructure.Persistence.PersistentItem(destination.Id.ToString("D"), destination.TenantId, destination)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var destination in items.Select(item => item.Entity).OfType<IntegrationDestination>())
        {
            _destinations[destination.Id] = destination;
        }
    }

    public Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (_destinations.TryGetValue(id, out var dest) && dest.TenantId == tenantId)
        {
            return Task.FromResult<IntegrationDestination?>(dest);
        }
        return Task.FromResult<IntegrationDestination?>(null);
    }

    public Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var results = _destinations.Values
            .Where(d => d.TenantId == tenantId)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationDestination>>(results);
    }

    public Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default)
    {
        var results = _destinations.Values
            .Where(d => d.TenantId == tenantId && d.DestinationType == destinationType)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationDestination>>(results);
    }

    public Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        var results = _destinations.Values
            .Where(d => d.TenantId == tenantId && d.IsEnabled && d.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToList();
        return Task.FromResult<IEnumerable<IntegrationDestination>>(results);
    }

    public Task<IntegrationDestination> CreateAsync(IntegrationDestination destination, CancellationToken ct = default)
    {
        if (destination.Id == Guid.Empty)
        {
            destination.Id = Guid.NewGuid();
        }
        destination.CreatedAtUtc = DateTimeOffset.UtcNow;
        destination.UpdatedAtUtc = DateTimeOffset.UtcNow;
        destination.Version = 1;

        if (!_destinations.TryAdd(destination.Id, destination))
        {
            throw new InvalidOperationException($"Destination with ID {destination.Id} already exists.");
        }

        return Task.FromResult(destination);
    }

    public Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default)
    {
        if (!_destinations.TryGetValue(destination.Id, out var existing))
        {
            throw new KeyNotFoundException($"Destination with ID {destination.Id} not found.");
        }

        if (existing.Version != destination.Version)
        {
            throw new InvalidOperationException("Concurrency conflict: destination has been modified.");
        }

        destination.UpdatedAtUtc = DateTimeOffset.UtcNow;
        destination.Version += 1;

        _destinations[destination.Id] = destination;
        return Task.FromResult(destination);
    }

    public Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default)
    {
        if (!_destinations.TryGetValue(id, out var stored) || stored.TenantId != tenantId) return Task.FromResult(false);
        lock (stored)
        {
            if (stored.ConfigurationJson != expected) return Task.FromResult(false);
            stored.ConfigurationJson = replacement;
            return Task.FromResult(true);
        }
    }

    public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (!_destinations.TryGetValue(id, out var dest) || dest.TenantId != tenantId)
        {
            throw new KeyNotFoundException($"Destination with ID {id} not found for tenant {tenantId}.");
        }

        _destinations.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        var exists = _destinations.Values.Any(d =>
            d.TenantId == tenantId &&
            d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            (excludeId == null || d.Id != excludeId));
        return Task.FromResult(exists);
    }
}
