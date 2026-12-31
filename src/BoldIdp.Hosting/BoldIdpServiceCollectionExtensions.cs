using BoldIdp.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Adds Bold IDP to an app.</summary>
public static class BoldIdpServiceCollectionExtensions
{
    /// <summary>
    /// Adds Bold IDP. Your app then gets <see cref="IBoldIdpClient"/>, and Bold IDP reads documents in the background while your app runs.
    /// Its own services stay apart from yours. The app does not start when a required setting is missing.
    /// </summary>
    /// <param name="services">The services of your app.</param>
    /// <param name="configure">Sets at least <see cref="BoldIdpOptions.SignIn"/>, the database and <see cref="BoldIdpOptions.SecretEncryptionKey"/>.</param>
    /// <exception cref="InvalidOperationException">Bold IDP was already added.</exception>
    public static IServiceCollection AddBoldIdp(this IServiceCollection services, Action<BoldIdpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(s => s.ServiceType == typeof(IBoldIdpClient))) throw new InvalidOperationException("AddBoldIdp was already called.");

        var options = new BoldIdpOptions();
        configure(options);
        services.AddSingleton(sp => new BoldIdpRuntime(options, sp.GetRequiredService<IHostEnvironment>(), sp.GetRequiredService<ILoggerFactory>()));
        services.AddHostedService(sp => sp.GetRequiredService<BoldIdpRuntime>());
        services.AddSingleton<IBoldIdpClient, BoldIdpClient>();
        return services;
    }
}
