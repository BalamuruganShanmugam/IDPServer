using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Integration destinations, one real column per property. <c>Version</c> is the optimistic-concurrency token. Read and written on every call.
/// Passwords, keys and tokens in <c>ConfigurationJson</c> are encrypted in the database and decrypted when they are read.</summary>
public sealed class DatabaseIntegrationDestinationRepository : IIntegrationDestinationRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;
    private readonly ISecretProtector _protector;

    public DatabaseIntegrationDestinationRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store, ISecretProtector protector)
    {
        _contexts = contexts;
        _store = store;
        _protector = protector;
    }

    public async Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return Decrypt(await db.IntegrationDestinations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct));
    }

    public async Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationDestinations.AsNoTracking().Where(x => x.TenantId == tenantId).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
    }

    public async Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationDestinations.AsNoTracking().Where(x => x.TenantId == tenantId && x.DestinationType == destinationType).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
    }

    public async Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        return DecryptAll(await db.IntegrationDestinations.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsEnabled && x.Status == IntegrationConfigStatus.Active)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct));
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

        // The caller keeps its readable configuration; only the row gets the encrypted one.
        var row = db.IntegrationDestinations.Add(destination);
        var configuration = destination.ConfigurationJson;
        try
        {
            destination.ConfigurationJson = SavedSecrets.Encrypt(configuration, _protector.Protect);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            row.State = EntityState.Detached;
            destination.ConfigurationJson = configuration;
        }

        return destination;
    }

    public async Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var stored = await db.IntegrationDestinations.FirstOrDefaultAsync(x => x.Id == destination.Id, ct)
            ?? throw new KeyNotFoundException($"Destination with ID {destination.Id} not found.");
        if (stored.Version != destination.Version)
        {
            throw new DestinationChangedException();
        }

        destination.UpdatedAtUtc = DateTimeOffset.UtcNow;
        destination.Version += 1;
        db.Entry(stored).CurrentValues.SetValues(destination);
        stored.ConfigurationJson = SavedSecrets.Encrypt(destination.ConfigurationJson, _protector.Protect);
        // The version the caller loaded is the original value, so a concurrent update (which changed the stored version) makes this save fail.
        db.Entry(stored).Property(x => x.Version).OriginalValue = destination.Version - 1;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            destination.Version -= 1;
            throw new DestinationChangedException();
        }

        return destination;
    }

    public async Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        // Encrypting the same text twice gives two different values, so the readable text is compared and then exactly the row that was read is replaced.
        var stored = await db.IntegrationDestinations.Where(x => x.Id == id && x.TenantId == tenantId).Select(x => x.ConfigurationJson).FirstOrDefaultAsync(ct);
        return stored is not null && SavedSecrets.Decrypt(stored, _protector.Unprotect) == SavedSecrets.Decrypt(expected, _protector.Unprotect)
            && await ReplaceAsync(db, id, stored, SavedSecrets.Encrypt(replacement, _protector.Protect), ct);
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

    /// <summary>
    /// Encrypts the secrets of destinations that were saved in plain text by an earlier version. Returns how many were changed. Safe to
    /// run on every start and by several servers at once.
    /// </summary>
    public async Task<int> EncryptSavedSecretsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var changed = 0;
        foreach (var row in await db.IntegrationDestinations.AsNoTracking().Select(x => new { x.Id, x.ConfigurationJson }).ToListAsync(ct))
        {
            var encrypted = SavedSecrets.Encrypt(row.ConfigurationJson, _protector.Protect);
            if (encrypted != row.ConfigurationJson && await ReplaceAsync(db, row.Id, row.ConfigurationJson, encrypted, ct)) changed++;
        }

        return changed;
    }

    private static async Task<bool> ReplaceAsync(BoldIdpDbContext db, Guid id, string stored, string replacement, CancellationToken ct) =>
        await db.IntegrationDestinations.Where(x => x.Id == id && x.ConfigurationJson == stored)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigurationJson, replacement), ct) == 1;

    private IntegrationDestination? Decrypt(IntegrationDestination? destination)
    {
        if (destination is not null) destination.ConfigurationJson = SavedSecrets.Decrypt(destination.ConfigurationJson, _protector.Unprotect);
        return destination;
    }

    private List<IntegrationDestination> DecryptAll(List<IntegrationDestination> destinations)
    {
        destinations.ForEach(d => Decrypt(d));
        return destinations;
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}

/// <summary>Encrypts destination secrets saved in plain text by an earlier version, once the database is ready and before requests are served.</summary>
internal sealed class DestinationSecretUpgrade(DatabaseIntegrationDestinationRepository destinations, ILogger<DestinationSecretUpgrade> logger)
    : Microsoft.Extensions.Hosting.IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var changed = await destinations.EncryptSavedSecretsAsync(cancellationToken);
            if (changed > 0) logger.LogInformation("Encrypted the saved secrets of {Count} destination(s).", changed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DatabaseSchemaException)
        {
            // Destinations still work with a secret in plain text, so the server starts; the next start tries again.
            logger.LogError(ex, "The saved secrets of destinations could not be encrypted. Some may still be in plain text in the database.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
