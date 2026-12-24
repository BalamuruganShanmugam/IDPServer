using BoldIdp.Application.Ai;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Infrastructure.Ai;

public static class AiInfrastructureRegistration
{
    /// <summary>The AI client and the in-memory stores (replaced by <see cref="UseAiDatabase"/> when a database is configured).</summary>
    public static IServiceCollection AddAiInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IAiClient, SyncfusionAiClient>();
        services.AddSingleton<IAiSensitiveDetector, SyncfusionSensitiveDetector>();
        services.AddSingleton<IDocumentTextLayerReader, PdfTextLayerLineReader>();
        services.AddSingleton<IAiSettingsRepository, InMemoryAiSettingsRepository>();
        services.AddSingleton<IAiUsageRepository, InMemoryAiUsageRepository>();
        return services;
    }

    public static IServiceCollection UseAiDatabase(this IServiceCollection services)
    {
        services.AddSingleton<IAiSettingsRepository, DatabaseAiSettingsRepository>();
        services.AddSingleton<IAiUsageRepository, DatabaseAiUsageRepository>();
        return services;
    }
}

/// <summary><see cref="IDocumentTextLayerReader"/> over <see cref="PdfTextLayerReader"/> (the reader the highlight narrowing already uses).</summary>
public sealed class PdfTextLayerLineReader : IDocumentTextLayerReader
{
    private readonly Microsoft.Extensions.Logging.ILogger<PdfTextLayerLineReader> _logger;

    public PdfTextLayerLineReader(Microsoft.Extensions.Logging.ILogger<PdfTextLayerLineReader> logger) => _logger = logger;

    public IReadOnlyList<BoldIdp.Domain.OcrTextLine> Read(byte[] content) =>
        content is { Length: > 0 } ? PdfTextLayerReader.Read(content, _logger) : [];
}
