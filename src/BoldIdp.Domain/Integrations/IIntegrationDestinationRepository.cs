namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Repository for IntegrationDestination aggregate (DDD pattern).
/// Handles persistence of destination configurations.
/// </summary>
public interface IIntegrationDestinationRepository
{
    /// <summary>
    /// Get a destination by ID with tenant validation
    /// </summary>
    Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Replaces the configuration only when it is still <paramref name="expected"/>; false otherwise. For a value the server found by
    /// itself: the version stays, so an edit that is open can still be saved.
    /// </summary>
    Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default);

    /// <summary>
    /// Get all destinations for a tenant
    /// </summary>
    Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Get destinations of a specific type for a tenant
    /// </summary>
    Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default);

    /// <summary>
    /// Get only active (enabled and tested) destinations
    /// </summary>
    Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Create a new destination
    /// </summary>
    Task<IntegrationDestination> CreateAsync(IntegrationDestination destination, CancellationToken ct = default);

    /// <summary>
    /// Update an existing destination
    /// </summary>
    Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default);

    /// <summary>
    /// Delete a destination
    /// </summary>
    Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Check if a destination name already exists in the tenant
    /// </summary>
    Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default);
}
