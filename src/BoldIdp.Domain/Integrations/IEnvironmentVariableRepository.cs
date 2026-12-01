namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Repository for EnvironmentVariable aggregate.
/// </summary>
public interface IEnvironmentVariableRepository
{
    Task<EnvironmentVariable?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    Task<EnvironmentVariable?> GetByNameAsync(string name, Guid tenantId, CancellationToken ct = default);

    Task<IEnumerable<EnvironmentVariable>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default);

    Task<EnvironmentVariable> CreateAsync(EnvironmentVariable variable, CancellationToken ct = default);

    Task<EnvironmentVariable> UpdateAsync(EnvironmentVariable variable, CancellationToken ct = default);

    Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default);
}
