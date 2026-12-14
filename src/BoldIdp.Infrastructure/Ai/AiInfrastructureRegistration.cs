using BoldIdp.Application.Ai;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Infrastructure.Ai;

public static class AiInfrastructureRegistration
{
    /// <summary>The AI client and the in-memory stores (replaced by <see cref="UseAiDatabase"/> when a database is configured).</summary>
    public static IServiceCollection AddAiInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient(OpenAiCompatibleClient.HttpClientName);
        services.AddSingleton<IAiClient, OpenAiCompatibleClient>();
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
