namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Repository for IntegrationSource aggregate (DDD pattern).
/// Handles persistence of source configurations.
/// </summary>
public interface IIntegrationSourceRepository
{
    /// <summary>
    /// Get a source by ID with tenant validation
    /// </summary>
    Task<IntegrationSource?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Get all sources for a tenant
    /// </summary>
    Task<IEnumerable<IntegrationSource>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Get sources of a specific type for a tenant
    /// </summary>
    Task<IEnumerable<IntegrationSource>> GetByTypeAsync(Guid tenantId, IntegrationSourceType sourceType, CancellationToken ct = default);

    /// <summary>
    /// Get only active (enabled and tested) sources
    /// </summary>
    Task<IEnumerable<IntegrationSource>> GetActiveAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Create a new source
    /// </summary>
    Task<IntegrationSource> CreateAsync(IntegrationSource source, CancellationToken ct = default);

    /// <summary>
    /// Update an existing source
    /// </summary>
    Task<IntegrationSource> UpdateAsync(IntegrationSource source, CancellationToken ct = default);

    /// <summary>
    /// Delete a source
    /// </summary>
    Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Check if a source name already exists in the tenant
    /// </summary>
    Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default);
}
