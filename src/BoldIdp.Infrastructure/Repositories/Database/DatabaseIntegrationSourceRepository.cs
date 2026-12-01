using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Integration sources, one real column per property. <c>Version</c> is the optimistic-concurrency token. Read and written on every call.</summary>
public sealed class DatabaseIntegrationSourceRepository : IIntegrationSourceRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseIntegrationSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<IntegrationSource?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationSources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IEnumerable<IntegrationSource>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationSources.AsNoTracking().Where(x => x.TenantId == tenantId).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IEnumerable<IntegrationSource>> GetByTypeAsync(Guid tenantId, IntegrationSourceType sourceType, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationSources.AsNoTracking().Where(x => x.TenantId == tenantId && x.SourceType == sourceType).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IEnumerable<IntegrationSource>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.IntegrationSources.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsEnabled && x.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<IntegrationSource> CreateAsync(IntegrationSource source, CancellationToken ct = default)
    {
        if (source.Id == Guid.Empty)
        {
            source.Id = Guid.NewGuid();
        }

        source.CreatedAtUtc = DateTimeOffset.UtcNow;
        source.UpdatedAtUtc = DateTimeOffset.UtcNow;
        source.Version = 1;

        await using var db = await OpenAsync(ct);
        if (await db.IntegrationSources.AnyAsync(x => x.Id == source.Id, ct))
        {
            throw new InvalidOperationException($"Source with ID {source.Id} already exists.");
        }

        db.IntegrationSources.Add(source);
        await db.SaveChangesAsync(ct);
        db.Entry(source).State = EntityState.Detached;
        return source;
    }

    public async Task<IntegrationSource> UpdateAsync(IntegrationSource source, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var stored = await db.IntegrationSources.FirstOrDefaultAsync(x => x.Id == source.Id, ct)
            ?? throw new KeyNotFoundException($"Source with ID {source.Id} not found.");
        if (stored.Version != source.Version)
        {
            throw new InvalidOperationException("Concurrency conflict: source has been modified.");
        }

        source.UpdatedAtUtc = DateTimeOffset.UtcNow;
        source.Version += 1;
        db.Entry(stored).CurrentValues.SetValues(source);
        // The version the caller loaded is the original value, so a concurrent update (which changed the stored version) makes this save fail.
        db.Entry(stored).Property(x => x.Version).OriginalValue = source.Version - 1;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            source.Version -= 1;
            throw new InvalidOperationException("Concurrency conflict: source has been modified.");
        }

        return source;
    }

    public async Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var deleted = await db.IntegrationSources.Where(x => x.Id == id && x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        if (deleted == 0)
        {
            throw new KeyNotFoundException($"Source with ID {id} not found for tenant {tenantId}.");
        }
    }

    public async Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var lower = name.ToLower();
        return await db.IntegrationSources.AnyAsync(x => x.TenantId == tenantId && x.Name.ToLower() == lower && (excludeId == null || x.Id != excludeId), ct);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}
