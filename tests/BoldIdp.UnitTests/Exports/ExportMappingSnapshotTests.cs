using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: each export keeps the field mapping it was created with; a rename reaches only new exports.</summary>
public sealed class ExportMappingSnapshotTests
{
    private const string Schema = "Invoice";
    private static readonly SchemaFieldChange Rename = new(SchemaFieldChangeKind.Renamed, "Vendor", "Supplier");

    private sealed class Capture : IRestDestinationDispatcher, IDatabaseDestinationDispatcher
    {
        public IReadOnlyDictionary<string, object?> Sent = new Dictionary<string, object?>();
        public DatabaseWrite? Written;

        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Sent = request.Payload;
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }

        public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default)
        {
            Written = write;
            return Task.FromResult(new DatabaseOperationResult(true, "ok"));
        }

        public Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static string Rest(string rules) => new JsonObject { ["url"] = "https://x.test", ["fieldMappings"] = "{\"Invoice\":" + rules + "}" }.ToJsonString();

    private static async Task<IReadOnlyDictionary<string, object?>> SendAsync(string config, string payload, string? saved)
    {
        var capture = new Capture();
        var result = await new DestinationOperationsService(capture, capture, null!).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, config, payload, Guid.NewGuid(), Guid.NewGuid(), default, Schema, saved);
        Assert.True(result.Success, result.Message);
        return capture.Sent;
    }

    private static string Reconcile(string config, IntegrationDestinationType type = IntegrationDestinationType.RESTWebhook) =>
        DestinationSchemaReconciler.Reconcile(type, config, Schema, [Rename]).ConfigJson;

    [Theory]
    [InlineData("{}", "Vendor", "Supplier")]
    [InlineData("""{"Vendor":{"name":"vendor_name"}}""", "vendor_name", "vendor_name")]
    public async Task A_waiting_export_keeps_the_old_name_after_a_rename_and_a_new_one_uses_the_new_name(string rules, string waiting, string fresh)
    {
        var before = Rest(rules);
        var saved = ExportMappingSnapshot.Take(IntegrationDestinationType.RESTWebhook, before, Schema);
        var after = Reconcile(before);

        Assert.Equal([waiting], (await SendAsync(after, """{"Vendor":"A"}""", saved)).Keys);
        Assert.Equal([fresh], (await SendAsync(after, """{"Supplier":"A"}""", ExportMappingSnapshot.Take(IntegrationDestinationType.RESTWebhook, after, Schema))).Keys);
    }

    [Fact]
    public async Task An_export_without_a_saved_mapping_uses_the_destination_mapping()
    {
        Assert.Equal(["v"], (await SendAsync(Rest("""{"Vendor":{"name":"v"}}"""), """{"Vendor":"A"}""", null)).Keys);
    }

    [Fact]
    public async Task A_database_export_keeps_its_table_and_columns()
    {
        var before = new JsonObject { ["server"] = "s", ["dbType"] = "PostgreSQL", ["schemaMappings"] = """{"Invoice":{"table":"inv","columnMap":"{\"Vendor\":\"VendorName\"}","excludedFields":"[\"Note\"]"}}""" }.ToJsonString();
        var saved = ExportMappingSnapshot.Take(IntegrationDestinationType.SqlDatabase, before, Schema);
        var capture = new Capture();

        await new DestinationOperationsService(capture, capture, null!).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, Reconcile(before, IntegrationDestinationType.SqlDatabase),
            """{"Vendor":"A","Note":"n"}""", Guid.NewGuid(), Guid.NewGuid(), default, Schema, saved);

        Assert.Equal("inv", capture.Written!.Main.Table);
        Assert.Equal([("Vendor", "VendorName")], capture.Written.Main.Columns.Select(c => (c.Source, c.Target)));
    }

    [Fact]
    public void The_saved_mapping_never_holds_a_secret_or_an_address()
    {
        var config = new JsonObject { ["server"] = "db.example.test", ["secret"] = "p@ss", ["user"] = "u", ["schemaMappings"] = """{"Invoice":{"table":"inv"}}""" }.ToJsonString();
        var saved = ExportMappingSnapshot.Take(IntegrationDestinationType.SqlDatabase, config, Schema);
        Assert.Equal("""{"table":"inv"}""", saved);
    }

    // ---- which exports a change reaches ------------------------------------------------------------------------

    private static async Task<(InMemoryExportJobRepository Jobs, ExportJob Waiting, ExportJob Failed, ExportJob Exported)> JobsAsync(string destination, string? saved)
    {
        var jobs = new InMemoryExportJobRepository();
        ExportJob Make(Action<ExportJob> to)
        {
            var j = ExportJob.CreatePending(Guid.NewGuid(), Schema, "m", "1", destination, "c", "{}", "h", "t", DateTimeOffset.UtcNow, saved);
            to(j);
            jobs.SaveAsync(j).GetAwaiter().GetResult();
            return j;
        }

        var waiting = Make(_ => { });
        var failed = Make(j => { for (var i = 0; i < ExportJob.MaximumAttempts; i++) { j.Queue(DateTimeOffset.UtcNow); j.StartExecution(DateTimeOffset.UtcNow); j.MarkFailed(DateTimeOffset.UtcNow, "x"); } });
        var exported = Make(j => { j.Queue(DateTimeOffset.UtcNow); j.StartExecution(DateTimeOffset.UtcNow); j.MarkExported(DateTimeOffset.UtcNow); });
        Assert.Equal(ExportStatus.FailedPermanent, failed.Status);
        await Task.CompletedTask;
        return (jobs, waiting, failed, exported);
    }

    [Fact]
    public async Task A_schema_change_saves_the_mapping_of_older_unfinished_exports_first()
    {
        var destinations = new InMemoryIntegrationDestinationRepository();
        var before = Rest("""{"Vendor":{"name":"v"}}""");
        var destination = await destinations.CreateAsync(new IntegrationDestination { TenantId = new("00000000-0000-0000-0000-000000000001"), Name = "d", DestinationType = IntegrationDestinationType.RESTWebhook, ConfigurationJson = before });
        var (jobs, waiting, failed, exported) = await JobsAsync(destination.Id.ToString(), null);
        var service = new SchemaChangeService(null!, destinations, new InMemoryReviewRepository(), null!, null!, new BoldIdp.Infrastructure.InMemoryDocumentRepository(), exports: jobs);

        await service.ApplyAsync(Schema, [Rename], "1", "2", default);

        var expected = ExportMappingSnapshot.Take(IntegrationDestinationType.RESTWebhook, before, Schema);
        Assert.Equal(expected, (await jobs.GetAsync(waiting.Id))!.MappingSnapshot);
        Assert.Equal(expected, (await jobs.GetAsync(failed.Id))!.MappingSnapshot);
        Assert.Null((await jobs.GetAsync(exported.Id))!.MappingSnapshot);
    }

    [Fact]
    public async Task A_mapping_corrected_by_hand_reaches_the_failed_exports_only()
    {
        var before = Rest("""{"Vendor":{"name":"wrong"}}""");
        var after = Rest("""{"Vendor":{"name":"right"}}""");
        var saved = ExportMappingSnapshot.Take(IntegrationDestinationType.RESTWebhook, before, Schema);
        var (jobs, waiting, failed, _) = await JobsAsync("d1", saved);
        var (_, _, otherFailed, _) = await JobsAsync("d2", saved);
        await jobs.SaveAsync(otherFailed);

        await ExportMappingSnapshot.CorrectFailedAsync(jobs, "d1", IntegrationDestinationType.RESTWebhook, before, after, default);

        Assert.Equal(["right"], (await SendAsync(after, """{"Vendor":"A"}""", (await jobs.GetAsync(failed.Id))!.MappingSnapshot)).Keys);
        Assert.Equal(["wrong"], (await SendAsync(after, """{"Vendor":"A"}""", (await jobs.GetAsync(waiting.Id))!.MappingSnapshot)).Keys);
        Assert.Equal(saved, (await jobs.GetAsync(otherFailed.Id))!.MappingSnapshot);
    }

    [Fact]
    public async Task An_edit_that_leaves_the_mapping_alone_keeps_the_saved_mapping_after_a_rename()
    {
        // Failed, then the field was renamed, then a person fixed only the URL: the payload still has the old field name.
        var old = Rest("""{"Vendor":{"name":"v"}}""");
        var renamed = Reconcile(old);
        var urlFixed = renamed.Replace("https://x.test", "https://y.test", StringComparison.Ordinal);
        var saved = ExportMappingSnapshot.Take(IntegrationDestinationType.RESTWebhook, old, Schema);
        var (jobs, _, failed, _) = await JobsAsync("d1", saved);

        await ExportMappingSnapshot.CorrectFailedAsync(jobs, "d1", IntegrationDestinationType.RESTWebhook, renamed, urlFixed, default);
        Assert.Equal(saved, (await jobs.GetAsync(failed.Id))!.MappingSnapshot);

        // A later mapping correction of another field keeps the rule of the renamed one.
        var corrected = Rest("""{"Supplier":{"name":"v"},"Total":{"name":"amount"}}""");
        await ExportMappingSnapshot.CorrectFailedAsync(jobs, "d1", IntegrationDestinationType.RESTWebhook, urlFixed, corrected, default);
        Assert.Equal(["v", "amount"], (await SendAsync(corrected, """{"Vendor":"A","Total":"1"}""", (await jobs.GetAsync(failed.Id))!.MappingSnapshot)).Keys);
    }
}
