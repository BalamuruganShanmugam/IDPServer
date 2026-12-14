using BoldIdp.Domain.Ai;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Application.Ai;

/// <summary>Usage counting per tenant per day (requirements FR-6): calls, tokens and failures, per provider and model.</summary>
public sealed class AiUsageService
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;

    private readonly IAiUsageRepository _usage;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;

    public AiUsageService(IAiUsageRepository usage, ITenantProvider tenant, TimeProvider clock)
    {
        _usage = usage;
        _tenant = tenant;
        _clock = clock;
    }

    public DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    public Task RecordAsync(Guid tenantId, AiProvider provider, string model, AiCompletionResult result, CancellationToken cancellationToken = default) =>
        _usage.AddAsync(tenantId, Today, provider, model, Math.Max(0, result.InputTokens), Math.Max(0, result.OutputTokens), !result.Success, cancellationToken);

    /// <summary>Rows from <paramref name="from"/> to <paramref name="to"/> (default: the last 30 days, today included).</summary>
    public async Task<IReadOnlyList<AiUsageDto>> ListAsync(DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        var end = to ?? Today;
        var start = from ?? end.AddDays(-(DefaultDays - 1));
        if (start > end || end.DayNumber - start.DayNumber + 1 > MaxDays)
        {
            throw new AiSettingsValidationException(new[] { new AiSettingsError("from", $"Choose a range of 1 to {MaxDays} days.") });
        }

        var rows = await _usage.ListAsync(_tenant.GetTenantId(), start, end, cancellationToken);
        return rows.Select(r => new AiUsageDto(r.Day, r.Provider.ToString(), r.Model, r.Calls, r.InputTokens, r.OutputTokens, r.Failures)).ToArray();
    }
}

/// <summary>
/// Runs one AI request for the current tenant with its saved settings, and counts it. Classification and extraction
/// (later patches) call this; they never see the provider, the key or the settings. Returns a failed result, without
/// calling anything, when AI is off or the key cannot be read.
/// </summary>
public sealed class AiInvoker
{
    private readonly IAiSettingsRepository _settings;
    private readonly AiSettingsService _connections;
    private readonly IAiClient _client;
    private readonly AiUsageService _usage;
    private readonly ITenantProvider _tenant;

    public AiInvoker(IAiSettingsRepository settings, AiSettingsService connections, IAiClient client, AiUsageService usage, ITenantProvider tenant)
    {
        _settings = settings;
        _connections = connections;
        _client = client;
        _usage = usage;
        _tenant = tenant;
    }

    /// <summary>True when the tenant has AI turned on.</summary>
    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) =>
        (await _settings.GetAsync(_tenant.GetTenantId(), cancellationToken))?.Enabled == true;

    /// <summary>The tenant's masking settings (Off when AI has never been set up).</summary>
    public async Task<AiMaskingPolicy> MaskingPolicyAsync(CancellationToken cancellationToken = default) =>
        AiMaskingPolicy.From(await _settings.GetAsync(_tenant.GetTenantId(), cancellationToken));

    public async Task<AiCompletionResult> CompleteJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = _tenant.GetTenantId();
        var settings = await _settings.GetAsync(tenantId, cancellationToken);
        if (settings is null || !settings.Enabled)
        {
            return AiCompletionResult.Fail(AiFailure.NotConfigured, AiSettingsMessages.AiOff);
        }

        var (connection, error) = await _connections.ResolveConnectionAsync(settings, cancellationToken);
        if (connection is null)
        {
            return AiCompletionResult.Fail(AiFailure.NotConfigured, error!);
        }

        var result = await _client.CompleteJsonAsync(connection, request, cancellationToken);
        await _usage.RecordAsync(tenantId, settings.Provider, settings.Model, result, cancellationToken);
        return result with { Provider = settings.Provider, Model = settings.EffectiveModel };
    }
}

/// <summary>The PDF's own text lines with word boxes (from its text layer), for documents that were not OCR'd. Empty for other files.</summary>
public interface IDocumentTextLayerReader
{
    IReadOnlyList<BoldIdp.Domain.OcrTextLine> Read(byte[] content);
}

public static class AiApplicationRegistration
{
    public static IServiceCollection AddAiApplication(this IServiceCollection services)
    {
        services.AddScoped<AiSettingsService>();
        services.AddScoped<AiUsageService>();
        services.AddScoped<AiInvoker>();
        services.AddScoped<AiFieldExtractionService>();
        services.AddScoped<AiDocumentClassifier>();
        return services;
    }
}
