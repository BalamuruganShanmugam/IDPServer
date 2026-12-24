using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Integration destinations, one real column per property. <c>Version</c> is the optimistic-concurrency token. Read and written on every call.</summary>
public sealed class DatabaseIntegrationDestinationRepository : IIntegrationDestinationRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseIntegrationDestinationRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationDestinations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationDestinations.AsNoTracking().Where(x => x.TenantId == tenantId).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationDestinations.AsNoTracking().Where(x => x.TenantId == tenantId && x.DestinationType == destinationType).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationDestinations.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsEnabled && x.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IntegrationDestination> CreateAsync(IntegrationDestination destination, CancellationToken ct = default)
    {
        if (destination.Id == Guid.Empty)
        {
            destination.Id = Guid.NewGuid();
        }

        destination.CreatedAtUtc = DateTimeOffset.UtcNow;
        destination.UpdatedAtUtc = DateTimeOffset.UtcNow;
        destination.Version = 1;

        await using var db = await OpenAsync(ct);
        if (await db.IntegrationDestinations.AnyAsync(x => x.Id == destination.Id, ct))
        {
            throw new InvalidOperationException($"Destination with ID {destination.Id} already exists.");
        }

        db.IntegrationDestinations.Add(destination);
        await db.SaveChangesAsync(ct);
        db.Entry(destination).State = EntityState.Detached;
        return destination;
    }

    public async Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var stored = await db.IntegrationDestinations.FirstOrDefaultAsync(x => x.Id == destination.Id, ct)
            ?? throw new KeyNotFoundException($"Destination with ID {destination.Id} not found.");
        if (stored.Version != destination.Version)
        {
            throw new InvalidOperationException("Concurrency conflict: destination has been modified.");
        }

        destination.UpdatedAtUtc = DateTimeOffset.UtcNow;
        destination.Version += 1;
        db.Entry(stored).CurrentValues.SetValues(destination);
        // The version the caller loaded is the original value, so a concurrent update (which changed the stored version) makes this save fail.
        db.Entry(stored).Property(x => x.Version).OriginalValue = destination.Version - 1;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            destination.Version -= 1;
            throw new InvalidOperationException("Concurrency conflict: destination has been modified.");
        }

        return destination;
    }

    public async Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationDestinations.Where(x => x.Id == id && x.TenantId == tenantId && x.ConfigurationJson == expected)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigurationJson, replacement), ct) == 1;
    }

    public async Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var deleted = await db.IntegrationDestinations.Where(x => x.Id == id && x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        if (deleted == 0)
        {
            throw new KeyNotFoundException($"Destination with ID {id} not found for tenant {tenantId}.");
        }
    }

    public async Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var lower = name.ToLower();
        return await db.IntegrationDestinations.AnyAsync(x => x.TenantId == tenantId && x.Name.ToLower() == lower && (excludeId == null || x.Id != excludeId), ct);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}
