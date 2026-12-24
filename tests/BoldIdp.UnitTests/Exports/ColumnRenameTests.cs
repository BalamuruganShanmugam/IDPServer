using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: a database column is renamed with its field only in a table Bold IDP manages, and only when the person confirms.</summary>
public sealed class ColumnRenameTests
{
    private const string Schema = "Invoice";
    private static readonly Guid Tenant = new("00000000-0000-0000-0000-000000000001");
    private static readonly SchemaFieldChange[] Rename = [new(SchemaFieldChangeKind.Renamed, "Vendor", "Supplier"), new(SchemaFieldChangeKind.Renamed, "Lines.Amount", "Lines.Total")];

    /// <summary>A database with tables and columns; only the inspection and the renames matter here.</summary>
    private sealed class FakeDatabase : IDatabaseDestinationDispatcher
    {
        public Dictionary<string, (bool Managed, List<string> Columns)> Tables = new(StringComparer.OrdinalIgnoreCase);
        public List<DatabaseSchemaChange> Applied = [];
        public bool FailChanges;
        public bool Unreachable;

        public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
            Unreachable ? throw new TimeoutException() : Task.FromResult(Tables.TryGetValue(target.Table, out var t)
                ? new DatabaseTableInfo(target.Table, true, t.Managed, t.Columns.Select(c => new DatabaseColumnInfo(c, "text", false, true, false, false)).ToList())
                : new DatabaseTableInfo(target.Table, false, false, []));

        public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default)
        {
            if (FailChanges) return Task.FromResult(new DatabaseOperationResult(false, "no permission"));
            foreach (var c in changes) Tables[c.Table].Columns[Tables[c.Table].Columns.IndexOf(c.From!)] = c.To!;
            Applied.AddRange(changes);
            return Task.FromResult(new DatabaseOperationResult(true, "ok"));
        }

        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Env
    {
        public readonly FakeDatabase Db = new();
        public readonly InMemoryIntegrationDestinationRepository Destinations = new();
        public readonly InMemoryExportJobRepository Jobs = new();
        public IntegrationDestination Destination = null!;
        public SchemaChangeService Service = null!;

        public static async Task<Env> CreateAsync(string columnMap = "{}", bool managed = true, string? otherSchemas = null, bool failSave = false)
        {
            var env = new Env();
            env.Db.Tables["inv"] = (managed, ["IdpDocumentId", "Vendor", "Note"]);
            env.Db.Tables["inv_lines"] = (managed, ["Amount"]);
            var mappings = new JsonObject { [Schema] = new JsonObject { ["table"] = "inv", ["columnMap"] = columnMap, ["childTables"] = """{"Lines":{"table":"inv_lines","columnMap":{"Amount":""}}}""" } };
            if (otherSchemas is not null) mappings["Receipt"] = JsonNode.Parse(otherSchemas);
            env.Destination = await env.Destinations.CreateAsync(new IntegrationDestination
            {
                TenantId = Tenant,
                Name = "d",
                DestinationType = IntegrationDestinationType.SqlDatabase,
                ConfigurationJson = new JsonObject { ["dbType"] = "PostgreSQL", ["server"] = "s", ["database"] = "x", ["schemaMappings"] = mappings.ToJsonString() }.ToJsonString(),
            });
            env.Service = new SchemaChangeService(null!, failSave ? new FailingDestinations(env.Destinations) : env.Destinations, new InMemoryReviewRepository(), null!, null!,
                new BoldIdp.Infrastructure.InMemoryDocumentRepository(), exports: env.Jobs, operations: new DestinationOperationsService(null!, env.Db, null!));
            return env;
        }

        public async Task<ExportJob> WaitingAsync()
        {
            var job = ExportJob.CreatePending(Guid.NewGuid(), Schema, "m", "1", Destination.Id.ToString(), "c", "{}", "h", "t", DateTimeOffset.UtcNow,
                ExportMappingSnapshot.Take(IntegrationDestinationType.SqlDatabase, Destination.ConfigurationJson, Schema));
            await Jobs.SaveAsync(job);
            return job;
        }

        public async Task<Dictionary<string, string>> ConfigAsync() =>
            DestinationOperationsService.ParseConfig((await Destinations.GetByIdAsync(Destination.Id, Tenant, default))!.ConfigurationJson);

        /// <summary>The columns one payload is written to, as "table.column".</summary>
        public static List<string> Targets(Dictionary<string, string> config, string payload)
        {
            using var doc = JsonDocument.Parse(payload);
            var write = DestinationOperationsService.BuildWrite(DestinationOperationsService.ResolveSchemaMapping(config, Schema), doc.RootElement, null, "1", false);
            return new[] { write.Main }.Concat(write.Children).SelectMany(t => t.Columns.Select(c => $"{t.Table}.{c.Target}")).ToList();
        }
    }

    private sealed class FailingDestinations(IIntegrationDestinationRepository inner) : IIntegrationDestinationRepository
    {
        public Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) => inner.GetByIdAsync(id, tenantId, ct);
        public Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default) => inner.GetAllByTenantAsync(tenantId, ct);
        public Task<IntegrationDestination> CreateAsync(IntegrationDestination destination, CancellationToken ct = default) => inner.CreateAsync(destination, ct);
        public Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default) => throw new InvalidOperationException("changed by someone else");
        public Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default) => inner.GetByTypeAsync(tenantId, destinationType, ct);
        public Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default) => inner.GetActiveAsync(tenantId, ct);
        public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default) => inner.NameExistsAsync(name, tenantId, excludeId, ct);
        public Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default) => inner.TryReplaceConfigurationAsync(id, tenantId, expected, replacement, ct);
        public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default) => inner.DeleteAsync(id, tenantId, ct);
    }

    private const string OldPayload = """{"Vendor":"A","Note":"n","Lines":[{"Amount":"1"}]}""";
    private const string NewPayload = """{"Supplier":"A","Note":"n","Lines":[{"Total":"1"}]}""";

    [Fact]
    public async Task A_confirmed_rename_moves_the_column_the_destination_and_the_waiting_exports()
    {
        var env = await Env.CreateAsync();
        var waiting = await env.WaitingAsync();

        var outcome = await env.Service.ApplyAsync(Schema, Rename, "1", "2", default, [env.Destination.Id]);

        Assert.Equal(0, outcome.ColumnRenamesFailed);
        Assert.Equal(["IdpDocumentId", "Supplier", "Note"], env.Db.Tables["inv"].Columns);
        Assert.Equal(["Total"], env.Db.Tables["inv_lines"].Columns);
        Assert.Equal(["inv.Supplier", "inv.Note", "inv_lines.Total"], Env.Targets(await env.ConfigAsync(), NewPayload));
        // The waiting export still has the old field names, and writes to the renamed columns instead of adding the old ones again.
        var saved = (await env.Jobs.GetAsync(waiting.Id))!.MappingSnapshot;
        Assert.Equal(["inv.Supplier", "inv.Note", "inv_lines.Total"], Env.Targets(ExportMappingSnapshot.Overlay(IntegrationDestinationType.SqlDatabase, await env.ConfigAsync(), saved, Schema), OldPayload));
    }

    [Fact]
    public async Task Without_a_confirmation_nothing_in_the_database_changes_and_the_old_column_is_used()
    {
        var env = await Env.CreateAsync();
        await env.Service.ApplyAsync(Schema, Rename, "1", "2", default);
        Assert.Empty(env.Db.Applied);
        Assert.Equal(["inv.Vendor", "inv.Note", "inv_lines.Amount"], Env.Targets(await env.ConfigAsync(), NewPayload));
    }

    [Fact]
    public async Task A_field_renamed_before_its_table_exists_gets_the_new_column_name()
    {
        var env = await Env.CreateAsync();
        env.Db.Tables.Clear();
        var waiting = await env.WaitingAsync();
        Assert.Empty((await env.Service.ColumnRenamesAsync(env.Destination, Schema, Rename, default)).Renames); // nothing to ask

        var outcome = await env.Service.ApplyAsync(Schema, Rename, "1", "2", default);

        Assert.Equal(0, outcome.ColumnRenamesFailed);
        Assert.Empty(env.Db.Applied);
        Assert.Equal(["inv.Supplier", "inv.Note", "inv_lines.Total"], Env.Targets(await env.ConfigAsync(), NewPayload));
        // An export that waits must not create the table with the old name.
        var saved = (await env.Jobs.GetAsync(waiting.Id))!.MappingSnapshot;
        Assert.Equal(["inv.Supplier", "inv.Note", "inv_lines.Total"], Env.Targets(ExportMappingSnapshot.Overlay(IntegrationDestinationType.SqlDatabase, await env.ConfigAsync(), saved, Schema), OldPayload));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_table_that_does_not_exist_gets_the_new_name_when_the_rename_is_not_confirmed(bool refused)
    {
        var env = await Env.CreateAsync();
        env.Db.Tables.Remove("inv_lines");
        env.Db.FailChanges = refused; // confirmed, but the database refuses the rename of the other table
        var outcome = await env.Service.ApplyAsync(Schema, Rename, "1", "2", default, refused ? [env.Destination.Id] : null);
        Assert.Equal(refused ? 1 : 0, outcome.ColumnRenamesFailed);
        Assert.Equal(["inv.Vendor", "inv.Note", "inv_lines.Total"], Env.Targets(await env.ConfigAsync(), NewPayload));
    }

    [Theory]
    [InlineData("{\"Vendor\":\"VendorName\"}", null, "inv.VendorName")] // the person chose the name
    [InlineData("{}", "{\"table\":\"inv\"}", "inv.Vendor")] // another schema creates the same table
    public async Task A_missing_table_keeps_a_chosen_or_shared_column_name(string columnMap, string? other, string expected)
    {
        var env = await Env.CreateAsync(columnMap, otherSchemas: other);
        env.Db.Tables.Clear();
        await env.Service.ApplyAsync(Schema, Rename[..1], "1", "2", default);
        Assert.Contains(expected, Env.Targets(await env.ConfigAsync(), NewPayload));
    }

    [Fact]
    public async Task When_the_tables_cannot_be_read_the_old_name_is_kept()
    {
        var env = await Env.CreateAsync();
        env.Db.Tables.Clear();
        env.Db.Unreachable = true;
        await env.Service.ApplyAsync(Schema, Rename, "1", "2", default);
        Assert.Equal(["inv.Vendor", "inv.Note", "inv_lines.Amount"], Env.Targets(await env.ConfigAsync(), NewPayload));
    }

    [Theory]
    [InlineData("{}", false, null, false)] // not managed by Bold IDP
    [InlineData("""{"Vendor":"VendorName"}""", true, null, false)] // the person chose the column's name
    [InlineData("{}", true, """{"table":"inv"}""", false)] // another schema writes the table
    [InlineData("""{"Note":"Supplier"}""", true, null, false)] // the new name is used by another field
    [InlineData("{}", true, """{"table":"other"}""", true)]
    public async Task A_rename_is_offered_and_applied_only_where_it_is_safe(string columnMap, bool managed, string? other, bool offered)
    {
        var env = await Env.CreateAsync(columnMap, managed, other);
        var rename = Rename[..1];

        var offers = await env.Service.ColumnRenamesAsync(env.Destination, Schema, rename, default);
        Assert.Equal(offered ? ["inv: Vendor to Supplier"] : [], offers.Renames.Select(r => $"{r.Table}: {r.From} to {r.To}"));

        // Confirming a destination where nothing is offered changes no table.
        var outcome = await env.Service.ApplyAsync(Schema, rename, "1", "2", default, [env.Destination.Id]);
        Assert.Equal(offered ? (1, 0) : (0, 1), (env.Db.Applied.Count, outcome.ColumnRenamesFailed));
    }

    [Fact]
    public async Task A_new_column_name_already_in_the_table_is_not_offered()
    {
        var env = await Env.CreateAsync();
        env.Db.Tables["inv"].Columns.Add("supplier");
        Assert.Empty((await env.Service.ColumnRenamesAsync(env.Destination, Schema, Rename[..1], default)).Renames);
    }

    [Fact]
    public async Task A_rename_the_database_refuses_keeps_the_old_column_everywhere_and_is_reported()
    {
        var env = await Env.CreateAsync();
        env.Db.FailChanges = true;
        var outcome = await env.Service.ApplyAsync(Schema, Rename, "1", "2", default, [env.Destination.Id]);
        Assert.Equal(1, outcome.ColumnRenamesFailed);
        Assert.Equal(["inv.Vendor", "inv.Note", "inv_lines.Amount"], Env.Targets(await env.ConfigAsync(), NewPayload));
    }

    [Fact]
    public async Task When_the_destination_cannot_be_saved_the_columns_and_the_waiting_exports_go_back()
    {
        var env = await Env.CreateAsync(failSave: true);
        var waiting = await env.WaitingAsync();
        var before = (await env.Jobs.GetAsync(waiting.Id))!.MappingSnapshot;

        var outcome = await env.Service.ApplyAsync(Schema, Rename, "1", "2", default, [env.Destination.Id]);

        Assert.Equal(1, outcome.ColumnRenamesFailed);
        Assert.Contains("Vendor", env.Db.Tables["inv"].Columns);
        Assert.Equal(["Amount"], env.Db.Tables["inv_lines"].Columns);
        Assert.Equal(before, (await env.Jobs.GetAsync(waiting.Id))!.MappingSnapshot);
    }
}
