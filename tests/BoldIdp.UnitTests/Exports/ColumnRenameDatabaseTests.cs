using System.Data.Common;
using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: columns renamed in a real database while exports write to it, on PostgreSQL.</summary>
[Collection("DestinationDatabase")]
public sealed class PostgresColumnRenameTests() : ColumnRenameDatabaseTests(postgres: true)
{
    [PostgresFact] public Task Exports_running_while_a_column_is_renamed_never_add_the_old_column_again() => RunningExports();
    [PostgresFact] public Task A_rename_that_waits_too_long_for_an_export_changes_nothing_and_is_reported() => WaitTooLong();
    [PostgresFact] public Task An_export_waits_while_columns_are_renamed_and_is_tried_again_later() => ExportWaits();
    [PostgresFact] public Task Line_item_tables_never_opened_in_the_destination_are_asked_about_and_renamed() => LineItems(confirm: true);
    [PostgresFact] public Task Line_item_tables_keep_their_old_column_without_a_confirmation() => LineItems(confirm: false);
    [PostgresFact] public Task A_line_item_table_renamed_with_its_column_keeps_its_database_table() => TableAndColumn();
    [PostgresFact] public Task Waiting_exports_follow_a_rename_made_on_the_destination_screen() => DestinationScreen();
}

/// <summary>The same tests on SQL Server.</summary>
[Collection("DestinationDatabase")]
public sealed class SqlServerColumnRenameTests() : ColumnRenameDatabaseTests(postgres: false)
{
    [SqlServerFact] public Task Exports_running_while_a_column_is_renamed_never_add_the_old_column_again() => RunningExports();
    [SqlServerFact] public Task A_rename_that_waits_too_long_for_an_export_changes_nothing_and_is_reported() => WaitTooLong();
    [SqlServerFact] public Task An_export_waits_while_columns_are_renamed_and_is_tried_again_later() => ExportWaits();
    [SqlServerFact] public Task Line_item_tables_never_opened_in_the_destination_are_asked_about_and_renamed() => LineItems(confirm: true);
    [SqlServerFact] public Task Line_item_tables_keep_their_old_column_without_a_confirmation() => LineItems(confirm: false);
    [SqlServerFact] public Task A_line_item_table_renamed_with_its_column_keeps_its_database_table() => TableAndColumn();
    [SqlServerFact] public Task Waiting_exports_follow_a_rename_made_on_the_destination_screen() => DestinationScreen();
}

public abstract class ColumnRenameDatabaseTests(bool postgres) : IAsyncLifetime
{
    private static readonly Guid Tenant = new("00000000-0000-0000-0000-000000000001");
    private static readonly SchemaFieldChange[] Rename = [new(SchemaFieldChangeKind.Renamed, "Vendor", "Supplier"), new(SchemaFieldChangeKind.Renamed, "Lines.Amount", "Lines.Total")];
    private readonly string _database = "boldidp_rename_" + Guid.NewGuid().ToString("N");
    private readonly bool _skipped = postgres ? TestPostgres.SkipReason is not null : string.IsNullOrWhiteSpace(SqlServerFactAttribute.Server);

    // ---- cases -------------------------------------------------------------------------------------------------

    protected async Task RunningExports()
    {
        for (var round = 0; round < 15; round++)
        {
            var app = await App.CreateAsync(this, $"inv{round}", opened: round % 2 == 0);
            await app.DeliverAsync(await app.ExportAsync("first"));
            var jobs = new[] { await app.ExportAsync("a"), await app.ExportAsync("b"), await app.ExportAsync("c"), await app.ExportAsync("d") };
            var start = new TaskCompletionSource();
            var exports = jobs.Select((job, i) => Task.Run(async () => { await start.Task; await Task.Delay(i * (3 + round)); return await app.DeliverAsync(job); })).ToArray();
            var rename = Task.Run(async () => { await start.Task; await Task.Delay(round); return await app.Service.ApplyAsync("Invoice", Rename, "1", "2", default, [app.Destination.Id], NewSchema); });
            start.SetResult();

            var outcomes = await Task.WhenAll(exports);
            for (var i = 0; i < jobs.Length; i++)
                Assert.True(outcomes[i] == ExportExecutionOutcome.Succeeded, $"Round {round}, export {i}: {outcomes[i]}, {(await app.Jobs.GetAsync(jobs[i].Id))?.FailureReason}");
            Assert.Equal(0, (await rename).ColumnRenamesFailed);
            Assert.Equal(["IdpDocumentId", "Supplier"], await ColumnsAsync(app.Table));
            Assert.Equal(["IdpDocumentId", "IdpRowNumber", "Total"], await ColumnsAsync(app.Table + "_Lines"));
            Assert.Equal(["a", "b", "c", "d", "first"], await ValuesAsync(app.Table, "Supplier"));
            Assert.Equal(["a1", "b1", "c1", "d1", "first1"], await ValuesAsync(app.Table + "_Lines", "Total"));
        }
    }

    protected async Task WaitTooLong()
    {
        var app = await App.CreateAsync(this, "inv", opened: true, wait: TimeSpan.FromMilliseconds(300));
        await app.DeliverAsync(await app.ExportAsync("first"));
        await using (var running = await app.Operations.HoldTablesAsync(Tenant, app.Destination.ConfigurationJson, alone: false, default))
        {
            Assert.Null(running.Problem);
            Assert.Equal(1, (await app.Service.ApplyAsync("Invoice", Rename, "1", "2", default, [app.Destination.Id], NewSchema)).ColumnRenamesFailed);
        }

        Assert.Equal(["IdpDocumentId", "Vendor"], await ColumnsAsync("inv"));
        await app.DeliverAsync(await app.ExportAsync("next", NewPayload, NewSchema));
        Assert.Equal(["first", "next"], await ValuesAsync("inv", "Vendor"));
        Assert.Equal(["first1", "next1"], await ValuesAsync("inv_Lines", "Amount"));
        Assert.Equal(["IdpDocumentId", "Vendor"], await ColumnsAsync("inv"));
    }

    protected async Task ExportWaits()
    {
        var app = await App.CreateAsync(this, "inv", opened: true, wait: TimeSpan.FromMilliseconds(300));
        var job = await app.ExportAsync("a");
        await using (await app.Operations.HoldTablesAsync(Tenant, app.Destination.ConfigurationJson, alone: true, default))
        {
            Assert.Equal(ExportExecutionOutcome.Retrying, await app.DeliverAsync(job));
            Assert.Empty(await ColumnsAsync("inv"));
        }

        Assert.Equal(ExportExecutionOutcome.Succeeded, await app.DeliverAsync(job));
        Assert.Equal(["a"], await ValuesAsync("inv", "Vendor"));
    }

    protected async Task LineItems(bool confirm)
    {
        var app = await App.CreateAsync(this, "Invoice", opened: false);
        await app.DeliverAsync(await app.ExportAsync("first"));
        var waiting = await app.ExportAsync("waiting");

        var offer = await app.Service.PreviewAsync("invoice", NewSchema, [], default, mayRenameColumns: true);
        Assert.Equal(["Invoice.Vendor to Supplier", "Invoice_Lines.Amount to Total"], offer!.Destinations.Single().ColumnRenames!.Select(r => $"{r.Table}.{r.From} to {r.To}").Order(StringComparer.Ordinal));

        await app.Service.ApplyAsync("Invoice", Rename, "1", "2", default, confirm ? [app.Destination.Id] : null, NewSchema);
        await app.DeliverAsync(waiting);
        await app.DeliverAsync(await app.ExportAsync("next", NewPayload, NewSchema));

        Assert.Equal(["IdpDocumentId", confirm ? "Supplier" : "Vendor"], await ColumnsAsync("Invoice"));
        Assert.Equal(confirm ? ["IdpDocumentId", "IdpRowNumber", "Total"] : ["Amount", "IdpDocumentId", "IdpRowNumber"], await ColumnsAsync("Invoice_Lines"));
        Assert.Equal(["first1", "next1", "waiting1"], await ValuesAsync("Invoice_Lines", confirm ? "Total" : "Amount"));
    }

    protected async Task TableAndColumn()
    {
        var app = await App.CreateAsync(this, "Invoice", opened: false);
        await app.DeliverAsync(await app.ExportAsync("first"));
        var after = SchemaWith("Vendor", "Items", "Total");
        await app.Service.ApplyAsync("Invoice", [new(SchemaFieldChangeKind.Renamed, "Lines", "Items"), new(SchemaFieldChangeKind.Renamed, "Lines.Amount", "Items.Total")], "1", "2", default, [app.Destination.Id], after);
        await app.DeliverAsync(await app.ExportAsync("next", """{"Vendor":"#","Items":[{"Total":"#1"}]}""", after));

        Assert.Equal(["Invoice", "Invoice_Lines"], await TablesAsync());
        Assert.Equal(["first1", "next1"], await ValuesAsync("Invoice_Lines", "Total"));
        Assert.Equal(["IdpDocumentId", "IdpRowNumber", "Total"], await ColumnsAsync("Invoice_Lines"));
    }

    protected async Task DestinationScreen()
    {
        var app = await App.CreateAsync(this, "inv", opened: true);
        await app.DeliverAsync(await app.ExportAsync("first"));
        var waiting = await app.ExportAsync("waiting");
        DatabaseSchemaChange[] changes = [new("renameTable", "inv", "inv", "invoices"), new("renameColumn", "invoices", "Vendor", "Supplier"), new("renameColumn", "inv_Lines", "Amount", "Total")];

        Assert.True((await app.Operations.ApplyDatabaseChangesAsync(Tenant, app.Destination.ConfigurationJson, changes, default)).Success);
        await ExportMappingSnapshot.FollowRenamesAsync(app.Jobs, app.Destination.Id.ToString(), IntegrationDestinationType.SqlDatabase, app.Destination.ConfigurationJson, changes, default);
        await app.DeliverAsync(waiting);

        Assert.Equal(["inv_Lines", "invoices"], await TablesAsync());
        Assert.Equal(["IdpDocumentId", "Supplier"], await ColumnsAsync("invoices"));
        Assert.Equal(["first", "waiting"], await ValuesAsync("invoices", "Supplier"));
        Assert.Equal(["first1", "waiting1"], await ValuesAsync("inv_Lines", "Total"));
    }

    // ---- the application around a real database -----------------------------------------------------------------

    private const string OldPayload = """{"Vendor":"#","Lines":[{"Amount":"#1"}]}""";
    private const string NewPayload = """{"Supplier":"#","Lines":[{"Total":"#1"}]}""";
    private static SchemaDefinition OldSchema => SchemaWith("Vendor", "Lines", "Amount");
    private static SchemaDefinition NewSchema => SchemaWith("Supplier", "Lines", "Total");

    private static SchemaDefinition SchemaWith(string field, string table, string column)
    {
        static FieldDefinition F(string name, FieldDataType type, params FieldDefinition[] children) => new(name, type, false, null, 1, children: children);
        return new SchemaDefinition("Invoice", "Invoice", [F(field, FieldDataType.String), F(table, FieldDataType.Table, F(column, FieldDataType.String))]);
    }

    private sealed class NoSecrets(string password) : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default) => Task.FromResult(password);
    }

    /// <summary>The schema package before the change, for the preview; the exports take the schema they are given.</summary>
    private sealed class Packages : IExportMappingResolver
    {
        public Task<ExportMappingResolution> ResolveAsync(string? schemaName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExportMappingResolution(null, null, null, null, null, []));
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class App
    {
        public required string Table;
        public required DestinationOperationsService Operations;
        public required SchemaChangeService Service;
        public required IntegrationDestination Destination;
        public required ExportExecutor Executor;
        public InMemoryExportJobRepository Jobs = new();
        private InMemoryIntegrationDestinationRepository _destinations = new();

        public static async Task<App> CreateAsync(ColumnRenameDatabaseTests test, string table, bool opened, TimeSpan? wait = null)
        {
            var pg = test.IsPostgres ? new NpgsqlConnectionStringBuilder(TestPostgres.Server) : null;
            var dispatcher = new DatabaseDestinationDispatcher(new NoSecrets(pg?.Password ?? string.Empty));
            var operations = new DestinationOperationsService(null!, dispatcher, null!, new Packages()) { TablesWait = wait ?? TimeSpan.FromSeconds(30) };
            var mapping = new JsonObject { ["table"] = table, ["columnMap"] = "{}" };
            if (opened) mapping["childTables"] = new JsonObject { ["Lines"] = new JsonObject { ["table"] = table + "_Lines", ["columnMap"] = new JsonObject { ["Amount"] = "" } } }.ToJsonString();
            var config = new JsonObject { ["dbType"] = test.IsPostgres ? "PostgreSQL" : "SQL Server", ["database"] = test._database, ["schemaMappings"] = new JsonObject { ["Invoice"] = mapping }.ToJsonString() };
            if (pg is not null) (config["server"], config["user"]) = ($"{pg.Host}:{pg.Port}", pg.Username);
            else (config["server"], config["authMode"], config["trustServerCertificate"]) = (SqlServerFactAttribute.Server, "windows", "true");

            var destinations = new InMemoryIntegrationDestinationRepository();
            var destination = await destinations.CreateAsync(new IntegrationDestination { TenantId = Tenant, Name = "d", IsEnabled = true, DestinationType = IntegrationDestinationType.SqlDatabase, ConfigurationJson = config.ToJsonString() });
            var jobs = new InMemoryExportJobRepository();
            var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
            var metadata = new PackageMetadata(new PackageId("invoice"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SchemaSource.TenantDefined, true);
            await packages.AddAsync(new SchemaPackage(metadata, "Invoice", "Invoice", OldSchema, new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation()));
            return new App
            {
                Table = table,
                Operations = operations,
                Destination = destination,
                Jobs = jobs,
                _destinations = destinations,
                Service = new SchemaChangeService(packages, destinations, new InMemoryReviewRepository(), null!, null!, new BoldIdp.Infrastructure.InMemoryDocumentRepository(), exports: jobs, operations: operations),
                Executor = new ExportExecutor(jobs, new InMemoryDeliveryRecordRepository(), new InMemoryDeliveryAttemptRepository(), new InMemoryExportEventRepository(), new InMemoryExportExecutionLock(),
                    null!, null!, null!, NullLogger<ExportExecutor>.Instance, null, destinations, operations),
            };
        }

        /// <summary>An export as the application creates it: with the values and the mapping of this moment.</summary>
        public async Task<ExportJob> ExportAsync(string value, string payload = OldPayload, SchemaDefinition? schema = null)
        {
            var now = DateTimeOffset.UtcNow;
            var saved = (await _destinations.GetByIdAsync(Destination.Id, Tenant))!.ConfigurationJson;
            var job = ExportJob.CreatePending(Guid.NewGuid(), "Invoice", "m", "1", Destination.Id.ToString(), "c", payload.Replace("#", value), "h", "t", now,
                ExportMappingSnapshot.Take(IntegrationDestinationType.SqlDatabase, saved, "Invoice", schema ?? OldSchema));
            job.Queue(now);
            await Jobs.SaveAsync(job);
            return job;
        }

        public Task<ExportExecutionOutcome> DeliverAsync(ExportJob job) => Executor.ExecuteAsync(job.Id);
    }

    // ---- the database ------------------------------------------------------------------------------------------

    private bool IsPostgres { get; } = postgres;

    private DbConnection Connection(string? database = null) => IsPostgres
        ? new NpgsqlConnection(new NpgsqlConnectionStringBuilder(TestPostgres.Server) { Database = database ?? _database, Pooling = false }.ConnectionString)
        : new SqlConnection(new SqlConnectionStringBuilder { DataSource = SqlServerFactAttribute.Server, InitialCatalog = database ?? _database, IntegratedSecurity = true, TrustServerCertificate = true, Pooling = false }.ConnectionString);

    private async Task<string[]> QueryAsync(string sql, string? database = null)
    {
        await using var connection = Connection(database);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync()) values.Add(reader.IsDBNull(0) ? "(empty)" : reader.GetString(0));
        return values.Order(StringComparer.Ordinal).ToArray();
    }

    private string Quote(string name) => IsPostgres ? $"\"{name}\"" : $"[{name}]";

    private Task<string[]> ColumnsAsync(string table) => QueryAsync($"SELECT column_name FROM information_schema.columns WHERE table_name = '{table}'");

    private Task<string[]> TablesAsync() => QueryAsync($"SELECT table_name FROM information_schema.tables WHERE table_schema = '{(IsPostgres ? "public" : "dbo")}'");

    private Task<string[]> ValuesAsync(string table, string column) => QueryAsync($"SELECT {Quote(column)} FROM {Quote(table)}");

    public async Task InitializeAsync()
    {
        if (!_skipped) await QueryAsync($"CREATE DATABASE {_database}", IsPostgres ? "postgres" : "master");
    }

    public async Task DisposeAsync()
    {
        if (_skipped) return;
        if (IsPostgres)
        {
            await QueryAsync($"DROP DATABASE {_database} WITH (FORCE)", "postgres");
            return;
        }

        await QueryAsync($"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE", "master");
        await QueryAsync($"DROP DATABASE {_database}", "master");
    }
}
