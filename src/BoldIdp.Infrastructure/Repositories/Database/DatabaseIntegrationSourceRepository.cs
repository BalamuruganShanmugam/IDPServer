using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Integration sources, one real column per property. <c>Version</c> is the optimistic-concurrency token. Read and written on every call.
/// Passwords, keys and tokens in <c>ConfigurationJson</c> are encrypted in the database and decrypted when they are read.</summary>
public sealed class DatabaseIntegrationSourceRepository : IIntegrationSourceRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;
    private readonly ISecretProtector _protector;

    public DatabaseIntegrationSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store, ISecretProtector protector)
    {
        _contexts = contexts;
        _store = store;
        _protector = protector;
    }

    public async Task<IntegrationSource?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return Decrypt(await db.IntegrationSources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct));
    }

    public async Task<IEnumerable<IntegrationSource>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationSources.AsNoTracking().Where(x => x.TenantId == tenantId).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
    }

    public async Task<IEnumerable<IntegrationSource>> GetByTypeAsync(Guid tenantId, IntegrationSourceType sourceType, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationSources.AsNoTracking().Where(x => x.TenantId == tenantId && x.SourceType == sourceType).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
    }

    public async Task<IEnumerable<IntegrationSource>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationSources.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsEnabled && x.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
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

        // The caller keeps its readable configuration; only the row gets the encrypted one.
        var row = db.IntegrationSources.Add(source);
        var configuration = source.ConfigurationJson;
        try
        {
            source.ConfigurationJson = SavedSecrets.Encrypt(configuration, _protector.Protect);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            row.State = EntityState.Detached;
            source.ConfigurationJson = configuration;
        }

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
        stored.ConfigurationJson = SavedSecrets.Encrypt(source.ConfigurationJson, _protector.Protect);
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

    /// <summary>
    /// Encrypts the secrets of sources that were saved in plain text by an earlier version. Returns how many were changed. Safe to run on
    /// every start and by several servers at once.
    /// </summary>
    public async Task<int> EncryptSavedSecretsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var changed = 0;
        foreach (var row in await db.IntegrationSources.AsNoTracking().Select(x => new { x.Id, x.ConfigurationJson }).ToListAsync(ct))
        {
            var encrypted = SavedSecrets.Encrypt(row.ConfigurationJson, _protector.Protect);
            if (encrypted == row.ConfigurationJson) continue;
            // Only exactly the text that was read is replaced, so a change made in the meantime is never overwritten.
            changed += await db.IntegrationSources.Where(x => x.Id == row.Id && x.ConfigurationJson == row.ConfigurationJson)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigurationJson, encrypted), ct);
        }

        return changed;
    }

    private IntegrationSource? Decrypt(IntegrationSource? source)
    {
        if (source is not null) source.ConfigurationJson = SavedSecrets.Decrypt(source.ConfigurationJson, _protector.Unprotect);
        return source;
    }

    private List<IntegrationSource> DecryptAll(List<IntegrationSource> sources)
    {
        sources.ForEach(s => Decrypt(s));
        return sources;
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}

/// <summary>Encrypts source secrets saved in plain text by an earlier version, once the database is ready and before requests are served.</summary>
internal sealed class SourceSecretUpgrade(DatabaseIntegrationSourceRepository sources, ILogger<SourceSecretUpgrade> logger)
    : Microsoft.Extensions.Hosting.IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var changed = await sources.EncryptSavedSecretsAsync(cancellationToken);
            if (changed > 0) logger.LogInformation("Encrypted the saved secrets of {Count} source(s).", changed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DatabaseSchemaException)
        {
            // Sources still work with a secret in plain text, so the server starts; the next start tries again.
            logger.LogError(ex, "The saved secrets of sources could not be encrypted. Some may still be in plain text in the database.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
