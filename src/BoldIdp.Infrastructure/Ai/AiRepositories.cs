using System.Collections.Concurrent;
using BoldIdp.Application.Ai;
using BoldIdp.Domain.Ai;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>AI settings for Database:Provider = InMemory (nothing survives a restart).</summary>
public sealed class InMemoryAiSettingsRepository : IAiSettingsRepository
{
    private readonly ConcurrentDictionary<Guid, TenantAiSettings> _settings = new();

    public Task<TenantAiSettings?> GetAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_settings.TryGetValue(tenantId, out var settings) ? settings : null);

    public Task SaveAsync(TenantAiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings[settings.TenantId] = settings;
        return Task.CompletedTask;
    }
}

/// <summary>AI usage for Database:Provider = InMemory.</summary>
public sealed class InMemoryAiUsageRepository : IAiUsageRepository
{
    private readonly Dictionary<string, AiUsageDay> _rows = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public Task AddAsync(Guid tenantId, DateOnly day, AiProvider provider, string model, int inputTokens, int outputTokens, bool failed, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var id = AiUsageIds.For(tenantId, day, provider, model);
            if (!_rows.TryGetValue(id, out var row))
            {
                row = new AiUsageDay { TenantId = tenantId, Day = day, Provider = provider, Model = AiUsageIds.Model(model) };
                _rows[id] = row;
            }

            AiUsageIds.Add(row, inputTokens, outputTokens, failed);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AiUsageDay>> ListAsync(Guid tenantId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            IReadOnlyList<AiUsageDay> rows = _rows.Values
                .Where(r => r.TenantId == tenantId && r.Day >= from && r.Day <= to)
                .OrderBy(r => r.Day).ThenBy(r => r.Provider).ThenBy(r => r.Model, StringComparer.Ordinal)
                .Select(AiUsageIds.Copy)
                .ToArray();
            return Task.FromResult(rows);
        }
    }
}

internal static class AiUsageIds
{
    public static string Model(string model) => model.Length <= TenantAiSettings.MaxModelLength ? model : model[..TenantAiSettings.MaxModelLength];

    public static string For(Guid tenantId, DateOnly day, AiProvider provider, string model) =>
        $"{tenantId:D}|{day:yyyy-MM-dd}|{provider}|{Model(model)}";

    public static void Add(AiUsageDay row, int inputTokens, int outputTokens, bool failed)
    {
        row.Calls++;
        row.InputTokens += Math.Max(0, inputTokens);
        row.OutputTokens += Math.Max(0, outputTokens);
        if (failed) row.Failures++;
    }

    public static AiUsageDay Copy(AiUsageDay r) => new()
    {
        TenantId = r.TenantId,
        Day = r.Day,
        Provider = r.Provider,
        Model = r.Model,
        Calls = r.Calls,
        InputTokens = r.InputTokens,
        OutputTokens = r.OutputTokens,
        Failures = r.Failures,
    };
}
