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
/// Skipped without a test database, see <see cref="PostgresFactAttribute"/>.
/// </summary>
public sealed class DatabaseMonitoringQueryTests : MonitoringQueryCases, IAsyncLifetime
{
    private readonly string _database = "boldidp_monitoring_" + Guid.NewGuid().ToString("N");
    private ServiceProvider? _services;

    public async Task InitializeAsync()
    {
        var options = new DatabaseOptions { Provider = "PostgreSql", ConnectionString = TestPostgres.Server + ";Database=" + _database, ApplyMigrationsOnStartup = true };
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
        await _services!.GetRequiredService<PersistentStateStore>().EnsureDatabaseReadyAsync();

        Use(new MonitoringSeed(_services!.GetRequiredService<BoldIdp.Domain.IDocumentRepository>(), _services!.GetRequiredService<IReviewRepository>(), _services!.GetRequiredService<IProcessingJobRepository>()),
            _services!.GetRequiredService<DatabaseMonitoringReadStore>(),
            _services!.GetRequiredService<ISchemaPackageRepository>());
    }

    public async Task DisposeAsync()
    {
        if (_services is null) return;
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }

        await _services!.DisposeAsync();
    }

    // The shared cases, marked so that they are skipped without a database.
    [PostgresFact] public override Task Summary_Counts_Today_Yesterday_Waiting_And_Estimate_For_The_Caller_Tenant_Only() => base.Summary_Counts_Today_Yesterday_Waiting_And_Estimate_For_The_Caller_Tenant_Only();

    [PostgresTheory]
    [InlineData("cost", "7d", null, "metric")]
    [InlineData("documents", "1h", null, "range")]
    [InlineData("documents", "6h", "day", "interval")]
    [InlineData("documents", "7d", "minute", "interval")]
    public override Task Timeseries_Rejects_Unknown_Values(string metric, string range, string? interval, string expected) =>
        base.Timeseries_Rejects_Unknown_Values(metric, range, interval, expected);

    [PostgresTheory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    public override Task Overview_Flags_A_Stuck_Schema_At_The_Threshold(int queued, bool stuck) =>
        base.Overview_Flags_A_Stuck_Schema_At_The_Threshold(queued, stuck);

    [PostgresFact] public override Task Summary_Estimate_Uses_Three_Minutes_Without_Review_History() => base.Summary_Estimate_Uses_Three_Minutes_Without_Review_History();
    [PostgresFact] public override Task Summary_Rates_Follow_The_Metric_Definitions() => base.Summary_Rates_Follow_The_Metric_Definitions();
    [PostgresFact] public override Task Summary_Rates_Are_Null_Without_Data_And_Bad_Range_Is_Rejected() => base.Summary_Rates_Are_Null_Without_Data_And_Bad_Range_Is_Rejected();
    [PostgresFact] public override Task Documents_Timeseries_Has_Every_Day_With_Zero_For_Empty_Days() => base.Documents_Timeseries_Has_Every_Day_With_Zero_For_Empty_Days();
    [PostgresFact] public override Task Run_Timeseries_Give_Hourly_Throughput_Queue_And_Duration_For_Six_Hours() => base.Run_Timeseries_Give_Hourly_Throughput_Queue_And_Duration_For_Six_Hours();
    [PostgresFact] public override Task Corrections_Rank_Fields_By_Share_Of_Approved_Reviews() => base.Corrections_Rank_Fields_By_Share_Of_Approved_Reviews();
    [PostgresFact] public override Task Sources_Group_Intake_Channels_And_Report_Unknown() => base.Sources_Group_Intake_Channels_And_Report_Unknown();
    [PostgresFact] public override Task Overview_Has_A_Row_Per_Enabled_Schema_And_The_Classifier() => base.Overview_Has_A_Row_Per_Enabled_Schema_And_The_Classifier();
    [PostgresFact] public override Task Overview_Is_Healthy_When_Work_Finished_Inside_The_Window() => base.Overview_Is_Healthy_When_Work_Finished_Inside_The_Window();
    [PostgresFact] public override Task Error_Log_Lists_Errors_And_Warnings_Newest_First_With_Filters() => base.Error_Log_Lists_Errors_And_Warnings_Newest_First_With_Filters();
    [PostgresFact] public override Task Error_Log_Csv_Escapes_Formulas() => base.Error_Log_Csv_Escapes_Formulas();
    [PostgresFact] public override Task Error_Log_Csv_Keeps_The_Newest_Ten_Thousand_Rows() => base.Error_Log_Csv_Keeps_The_Newest_Ten_Thousand_Rows();
    [PostgresFact] public override Task Error_Log_Rejects_Bad_Level_Dates_And_Paging() => base.Error_Log_Rejects_Bad_Level_Dates_And_Paging();
}
