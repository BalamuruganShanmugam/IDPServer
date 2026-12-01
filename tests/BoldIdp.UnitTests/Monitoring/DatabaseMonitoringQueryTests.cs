using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories.Database;
using BoldIdp.UnitTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>
/// The Monitor and Analytics cases against a real PostgreSQL database through <see cref="DatabaseMonitoringReadStore"/> (fresh database per test).
/// Set BOLDIDP_TEST_POSTGRES (for example "Host=localhost;Port=5432;Username=postgres;Password=postgres") to run them; without it they return at once.
/// </summary>
public sealed class DatabaseMonitoringQueryTests : MonitoringQueryCases, IAsyncLifetime
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("BOLDIDP_TEST_POSTGRES");
    private readonly string _database = "boldidp_monitoring_" + Guid.NewGuid().ToString("N");
    private ServiceProvider? _services;

    public async Task InitializeAsync()
    {
        if (Server is null) return;
        var options = new DatabaseOptions { Provider = "PostgreSql", ConnectionString = Server + ";Database=" + _database, ApplyMigrationsOnStartup = true };
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<DatabaseOptions>>(Options.Create(options));
        services.AddDbContextFactory<PostgreSqlBoldIdpDbContext>(b => b.UseNpgsql(options.ConnectionString));
        services.AddSingleton<IDbContextFactory<BoldIdpDbContext>, BoldIdpDbContextFactoryForTests>();
        services.AddSingleton<PersistenceSerializer>();
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<PersistentStateStore>>(NullLogger<PersistentStateStore>.Instance);
        services.AddSingleton<PersistentStateStore>();
        services.AddSingleton<BoldIdp.Domain.IDocumentRepository, DatabaseDocumentRepository>();
        services.AddSingleton<IReviewRepository, DatabaseReviewRepository>();
        services.AddSingleton<IProcessingJobRepository, DatabaseProcessingJobRepository>();
        services.AddSingleton<ISchemaPackageSource>(_ => new SystemSchemaPackageLibrary());
        services.AddSingleton<ISchemaPackageRepository, DatabaseSchemaPackageRepository>();
        services.AddSingleton<DatabaseMonitoringReadStore>();
        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<PersistentStateStore>().EnsureDatabaseReadyAsync();

        Use(new MonitoringSeed(_services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>(), _services.GetRequiredService<IReviewRepository>(), _services.GetRequiredService<IProcessingJobRepository>()),
            _services.GetRequiredService<DatabaseMonitoringReadStore>(),
            _services.GetRequiredService<ISchemaPackageRepository>());
    }

    public async Task DisposeAsync()
    {
        if (_services is null) return;
        await using (var db = await _services.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }

        await _services.DisposeAsync();
    }
}
