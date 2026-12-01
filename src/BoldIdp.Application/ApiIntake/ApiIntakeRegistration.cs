using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Application.ApiIntake;

public static class ApiIntakeApplicationRegistration
{
    /// <summary>S-009E application services. Infrastructure supplies the stores, the secret protector and the page counter.</summary>
    public static IServiceCollection AddApiIntakeApplication(this IServiceCollection services)
    {
        services.AddOptions<ApiIntakeOptions>().BindConfiguration(ApiIntakeOptions.SectionName);
        services.AddSingleton<ApiRateLimiter>();
        services.AddSingleton<ApiFailedAuthTracker>();
        services.AddScoped<ApiSourceService>();
        services.AddScoped<InboundUploadService>();
        return services;
    }
}
