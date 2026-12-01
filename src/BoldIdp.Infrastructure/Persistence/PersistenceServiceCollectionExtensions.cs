using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ApplicationBackgroundJobQueue = Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;

namespace BoldIdp.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers database persistence when <c>Database:Provider</c> is PostgreSql or SqlServer. With InMemory (the default)
    /// nothing is registered and the application behaves exactly as before.
    /// </summary>
    public static bool AddBoldIdpPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
        var provider = DatabaseProviderResolver.Resolve(options);
        if (provider == DatabaseProvider.InMemory)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new InvalidOperationException($"Database:ConnectionString is required when Database:Provider is {provider}.");
        }

        // Code first: one model, one EF Core context per engine, each with its own migration set compiled into this assembly.
        var commandTimeout = Math.Max(5, options.CommandTimeoutSeconds);
        switch (provider)
        {
            case DatabaseProvider.PostgreSql:
                services.AddDbContextFactory<PostgreSqlBoldIdpDbContext>(builder => builder.UseNpgsql(options.ConnectionString, npgsql =>
                {
                    npgsql.CommandTimeout(commandTimeout);
                    npgsql.EnableRetryOnFailure();
                }));
                services.AddSingleton<IDbContextFactory<BoldIdpDbContext>, BoldIdpDbContextFactory<PostgreSqlBoldIdpDbContext>>();
                break;

            case DatabaseProvider.SqlServer:
                services.AddDbContextFactory<SqlServerBoldIdpDbContext>(builder => builder.UseSqlServer(options.ConnectionString, sqlServer =>
                {
                    sqlServer.CommandTimeout(commandTimeout);
                    sqlServer.EnableRetryOnFailure();
                }));
                services.AddSingleton<IDbContextFactory<BoldIdpDbContext>, BoldIdpDbContextFactory<SqlServerBoldIdpDbContext>>();
                break;
        }

        services.AddSingleton<PersistenceSerializer>();
        services.AddSingleton<PersistentStateStore>();
        services.AddHostedService<PersistenceFlushService>();
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);
        return true;
    }

    /// <summary>
    /// Loads stored aggregates into a freshly created repository when persistence is enabled. Used by the repository
    /// factories in <c>AddInfrastructure</c>, so every consumer sees restored data from its first call.
    /// </summary>
    public static T RestorePersistentState<T>(this IServiceProvider services, T collection)
        where T : IPersistentCollection
    {
        services.GetService<PersistentStateStore>()?.Restore(collection);
        return collection;
    }
}

/// <summary>Writes changes to the database every <c>Database:FlushIntervalSeconds</c>, and once more at shutdown.</summary>
internal sealed class PersistenceFlushService : BackgroundService
{
    private static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(30);

    private readonly PersistentStateStore _store;
    private readonly IReadOnlyList<IPersistentCollection> _collections;
    private readonly TimeSpan _interval;
    private readonly ILogger<PersistenceFlushService> _logger;

    // Resolving the collections here restores them from the database before the host starts serving requests.
    public PersistenceFlushService(
        PersistentStateStore store,
        IEnumerable<IPersistentCollection> collections,
        IOptions<DatabaseOptions> options,
        ILogger<PersistenceFlushService> logger)
    {
        _store = store;
        _collections = collections.ToList();
        _interval = TimeSpan.FromSeconds(Math.Max(1, options.Value.FlushIntervalSeconds));
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await FlushSafelyAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        using var timeout = new CancellationTokenSource(ShutdownFlushTimeout);
        var written = await FlushSafelyAsync(timeout.Token);
        _logger.LogInformation("Shutdown save complete ({Count} change(s) written).", written);
    }

    private async Task<int> FlushSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _store.FlushAsync(_collections, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Saving changes to the database failed; retrying on the next cycle.");
            return 0;
        }
    }
}

/// <summary>Readiness check: the database accepts connections.</summary>
internal sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly PersistentStateStore _store;

    public DatabaseHealthCheck(PersistentStateStore store) => _store = store;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Database is reachable.")
                : HealthCheckResult.Unhealthy("Database is not reachable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Database is not reachable.", exception);
        }
    }
}
