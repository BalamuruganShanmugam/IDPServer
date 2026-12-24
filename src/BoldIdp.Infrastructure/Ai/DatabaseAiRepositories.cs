using BoldIdp.Application.Ai;
using BoldIdp.Domain.Ai;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>
/// AI settings on the generic entity table (<c>bold_entities</c>), so no migration is needed: kind <c>ai-settings</c>, id = tenant id.
/// </summary>
public sealed class DatabaseAiSettingsRepository : IAiSettingsRepository
{
    public const string Kind = "ai-settings";

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;

    public DatabaseAiSettingsRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task<TenantAiSettings?> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var id = tenantId.ToString("D");
        var payload = await db.Entities.AsNoTracking().Where(x => x.Kind == Kind && x.Id == id).Select(x => x.Payload).FirstOrDefaultAsync(cancellationToken);
        if (payload is null) return null;
        try
        {
            return (TenantAiSettings)_serializer.Deserialize(payload, typeof(TenantAiSettings));
        }
        catch (System.Text.Json.JsonException)
        {
            // Settings saved with a provider that has been removed (OpenRouter, Custom): treated as never saved.
            return null;
        }
    }

    public async Task SaveAsync(TenantAiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var id = settings.TenantId.ToString("D");
        var payload = _serializer.Serialize(settings);
        var row = await db.Entities.FirstOrDefaultAsync(x => x.Kind == Kind && x.Id == id, cancellationToken);
        if (row is null)
        {
            db.Entities.Add(new PersistedEntity { Kind = Kind, Id = id, TenantId = settings.TenantId, UpdatedAtUtc = DateTimeOffset.UtcNow, Payload = payload, PayloadHash = PersistenceSerializer.Hash(payload) });
        }
        else
        {
            row.Payload = payload;
            row.PayloadHash = PersistenceSerializer.Hash(payload);
            row.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// AI usage on the generic entity table: kind <c>ai-usage</c>, id <c>{tenant}|{yyyy-MM-dd}|{provider}|{model}</c>.
/// Additions are serialized within this server instance; a conflicting insert from another instance is retried.
/// </summary>
public sealed class DatabaseAiUsageRepository : IAiUsageRepository
{
    public const string Kind = "ai-usage";
    private const int MaxAttempts = 3;

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DatabaseAiUsageRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task AddAsync(Guid tenantId, DateOnly day, AiProvider provider, string model, int inputTokens, int outputTokens, bool failed, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        var id = AiUsageIds.For(tenantId, day, provider, model);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
                var row = await db.Entities.FirstOrDefaultAsync(x => x.Kind == Kind && x.Id == id, cancellationToken);
                var usage = row is null
                    ? new AiUsageDay { TenantId = tenantId, Day = day, Provider = provider, Model = AiUsageIds.Model(model) }
                    : (AiUsageDay)_serializer.Deserialize(row.Payload, typeof(AiUsageDay));
                AiUsageIds.Add(usage, inputTokens, outputTokens, failed);
                var payload = _serializer.Serialize(usage);
                if (row is null)
                {
                    db.Entities.Add(new PersistedEntity { Kind = Kind, Id = id, TenantId = tenantId, UpdatedAtUtc = DateTimeOffset.UtcNow, Payload = payload, PayloadHash = PersistenceSerializer.Hash(payload) });
                }
                else
                {
                    row.Payload = payload;
                    row.PayloadHash = PersistenceSerializer.Hash(payload);
                    row.UpdatedAtUtc = DateTimeOffset.UtcNow;
                }

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
                catch (DbUpdateException) when (attempt < MaxAttempts)
                {
                    // Another instance created the same row first; read it again and add to it.
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<AiUsageDay>> ListAsync(Guid tenantId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var payloads = await db.Entities.AsNoTracking().Where(x => x.Kind == Kind && x.TenantId == tenantId).Select(x => x.Payload).ToListAsync(cancellationToken);
        return payloads.Select(p => (AiUsageDay)_serializer.Deserialize(p, typeof(AiUsageDay)))
            .Where(r => r.Day >= from && r.Day <= to)
            .OrderBy(r => r.Day).ThenBy(r => r.Provider).ThenBy(r => r.Model, StringComparer.Ordinal)
            .ToArray();
    }
}
