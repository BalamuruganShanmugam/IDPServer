using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>Application services for built-in sign-in, users, roles and the admin audit log.</summary>
public static class IdentityApplicationRegistration
{
    public static IServiceCollection AddIdentityApplication(this IServiceCollection services)
    {
        services.AddOptions<IdentitySettings>().BindConfiguration(IdentitySettings.SectionName);
        services.AddSingleton<IPostConfigureOptions<IdentitySettings>, PublicUrlDefaults>();
        services.AddSingleton<UserMutationGate>();
        services.AddSingleton(sp => new AuthenticationCache(sp.GetService<TimeProvider>()));
        services.AddScoped<ISchemaOptionsSource, MediatorSchemaOptionsSource>();
        services.AddScoped<AdminAuditLog>();
        services.AddScoped<AdminAuditQueryService>();
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<AuthService>();
        services.TryAddScoped<ICallerPrincipalAccessor, NoCallerPrincipalAccessor>();
        services.AddScoped<ISchemaScopeResolver, SchemaScopeResolver>();
        services.AddScoped<ICallerSchemaScope, CallerSchemaScope>();
        services.AddScoped<PasswordResetService>();
        services.AddHostedService<IdentityBootstrapHostedService>();
        return services;
    }
}
