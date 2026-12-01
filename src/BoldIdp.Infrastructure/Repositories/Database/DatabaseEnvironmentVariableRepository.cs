using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Database repository for EnvironmentVariable aggregate.
/// </summary>
public sealed class DatabaseEnvironmentVariableRepository : IEnvironmentVariableRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseEnvironmentVariableRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<EnvironmentVariable?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.EnvironmentVariables.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<EnvironmentVariable?> GetByNameAsync(string name, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.EnvironmentVariables.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Name.ToLower() == name.ToLower(), ct);
    }

    public async Task<IEnumerable<EnvironmentVariable>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.EnvironmentVariables.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);
    }

    public async Task<EnvironmentVariable> CreateAsync(EnvironmentVariable variable, CancellationToken ct = default)
    {
        if (variable.Id == Guid.Empty)
        {
            variable.Id = Guid.NewGuid();
        }

        variable.CreatedAtUtc = DateTimeOffset.UtcNow;
        variable.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await using var db = await OpenAsync(ct);
        if (await db.EnvironmentVariables.AnyAsync(x => x.Id == variable.Id, ct))
        {
            throw new InvalidOperationException($"Variable with ID {variable.Id} already exists.");
        }

        db.EnvironmentVariables.Add(variable);
        await db.SaveChangesAsync(ct);
        db.Entry(variable).State = EntityState.Detached;
        return variable;
    }

    public async Task<EnvironmentVariable> UpdateAsync(EnvironmentVariable variable, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var stored = await db.EnvironmentVariables.FirstOrDefaultAsync(x => x.Id == variable.Id && x.TenantId == variable.TenantId, ct)
            ?? throw new KeyNotFoundException($"Variable with ID {variable.Id} not found.");

        variable.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.Entry(stored).CurrentValues.SetValues(variable);
        await db.SaveChangesAsync(ct);
        db.Entry(stored).State = EntityState.Detached;
        return variable;
    }

    public async Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var stored = await db.EnvironmentVariables.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
        if (stored is not null)
        {
            db.EnvironmentVariables.Remove(stored);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return await db.EnvironmentVariables.AsNoTracking().AnyAsync(x =>
            x.TenantId == tenantId &&
            x.Name.ToLower() == name.ToLower() &&
            (!excludeId.HasValue || x.Id != excludeId.Value), ct);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}
