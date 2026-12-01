using System.Collections.Concurrent;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;

namespace BoldIdp.Infrastructure.Repositories;

/// <summary>
/// In-memory repository for tenant-scoped environment variables.
/// </summary>
public sealed class InMemoryEnvironmentVariableRepository : IEnvironmentVariableRepository, IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, EnvironmentVariable> _variables = new();

    string IPersistentCollection.Kind => "environment-variable";

    Type IPersistentCollection.EntityType => typeof(EnvironmentVariable);

    IReadOnlyCollection<PersistentItem> IPersistentCollection.ExportItems() =>
        _variables.Values
            .Select(v => new PersistentItem(v.Id.ToString("D"), v.TenantId, v))
            .ToArray();

    void IPersistentCollection.ImportItems(IReadOnlyCollection<PersistentItem> items)
    {
        foreach (var variable in items.Select(i => i.Entity).OfType<EnvironmentVariable>())
        {
            _variables[variable.Id] = variable;
        }
    }

    public Task<EnvironmentVariable?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (_variables.TryGetValue(id, out var variable) && variable.TenantId == tenantId)
        {
            return Task.FromResult<EnvironmentVariable?>(variable);
        }

        return Task.FromResult<EnvironmentVariable?>(null);
    }

    public Task<EnvironmentVariable?> GetByNameAsync(string name, Guid tenantId, CancellationToken ct = default)
    {
        var match = _variables.Values
            .FirstOrDefault(v => v.TenantId == tenantId && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(match);
    }

    public Task<IEnumerable<EnvironmentVariable>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var results = _variables.Values
            .Where(v => v.TenantId == tenantId)
            .OrderBy(v => v.Name)
            .ToList();
        return Task.FromResult<IEnumerable<EnvironmentVariable>>(results);
    }

    public Task<EnvironmentVariable> CreateAsync(EnvironmentVariable variable, CancellationToken ct = default)
    {
        if (variable.Id == Guid.Empty)
        {
            variable.Id = Guid.NewGuid();
        }

        variable.CreatedAtUtc = DateTimeOffset.UtcNow;
        variable.UpdatedAtUtc = DateTimeOffset.UtcNow;

        if (!_variables.TryAdd(variable.Id, variable))
        {
            throw new InvalidOperationException($"Variable with ID {variable.Id} already exists.");
        }

        return Task.FromResult(variable);
    }

    public Task<EnvironmentVariable> UpdateAsync(EnvironmentVariable variable, CancellationToken ct = default)
    {
        if (!_variables.ContainsKey(variable.Id))
        {
            throw new KeyNotFoundException($"Variable with ID {variable.Id} not found.");
        }

        variable.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _variables[variable.Id] = variable;
        return Task.FromResult(variable);
    }

    public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (_variables.TryGetValue(id, out var variable) && variable.TenantId == tenantId)
        {
            _variables.TryRemove(id, out _);
        }

        return Task.CompletedTask;
    }

    public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        var exists = _variables.Values.Any(v =>
            v.TenantId == tenantId &&
            string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase) &&
            (!excludeId.HasValue || v.Id != excludeId.Value));

        return Task.FromResult(exists);
    }
}
