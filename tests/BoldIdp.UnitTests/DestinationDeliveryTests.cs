using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DestinationDeliveryTests
{
    private sealed class FakeRest : IRestDestinationDispatcher
    {
        public RestDeliveryRequest? Last;
        public Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }
    }

    private sealed class FakeSftp : ISftpDestinationDispatcher
    {
        public SftpDeliveryRequest? Last;
        public Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new SftpResult(true, "ok", []));
        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new SftpResult(true, "ok", []));
        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new SftpResult(true, "sent", ["a.json"]));
        }
    }

    private sealed class FakeDb : IDatabaseDestinationDispatcher
    {
        public DatabaseWrite? Write;
        public DatabaseTarget? Target;
        public IReadOnlyList<ColumnMapping>? Columns => Write?.Main.Columns;
        public DatabaseTableWrite? Child => Children?.FirstOrDefault();
        public IReadOnlyList<DatabaseTableWrite>? Children => Write?.Children;
        public List<DatabaseSchemaChange> Applied { get; } = [];
        public Dictionary<string, DatabaseTableInfo> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new DatabaseOperationResult(true, "ok"));
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DatabaseColumn>>([]);
        public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseTableSummary>>(Tables.Values.Where(t => t.Exists).Select(t => new DatabaseTableSummary(t.Table, t.Managed)).ToList());
        public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
            Task.FromResult(Tables.TryGetValue(target.Table, out var t) ? t : new DatabaseTableInfo(target.Table, false, false, []));
        public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default)
        {
            Write = write;
            Target = target;
            return Task.FromResult(new DatabaseOperationResult(true, "ok"));
        }
        public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default)
        {
            Target = target;
            Applied.AddRange(changes);
            return Task.FromResult(new DatabaseOperationResult(true, "ok"));
        }
    }

    private static DestinationOperationsService Create(FakeRest rest, FakeSftp sftp, FakeDb? db = null) => new(rest, db!, sftp);

    /// <summary>Resolves the Invoice schema: numbers, a table and a group, so database columns get their schema types.</summary>
    private sealed class FakeSchemas : BoldIdp.Application.Exports.IExportMappingResolver
    {
        private static BoldIdp.Domain.SchemaPackages.FieldDefinition F(string name, BoldIdp.Domain.SchemaPackages.FieldDataType type, params BoldIdp.Domain.SchemaPackages.FieldDefinition[] children) =>
            new(name, type, false, null, 1, children: children);

        public Task<BoldIdp.Application.Exports.ExportMappingResolution> ResolveAsync(string? schemaName, CancellationToken cancellationToken = default)
        {
            var schema = new BoldIdp.Domain.SchemaPackages.SchemaDefinition("Invoice", "Invoice",
            [
                F("InvoiceNumber", BoldIdp.Domain.SchemaPackages.FieldDataType.String),
                F("TotalAmount", BoldIdp.Domain.SchemaPackages.FieldDataType.Number),
                F("LineItems", BoldIdp.Domain.SchemaPackages.FieldDataType.Table, F("Description", BoldIdp.Domain.SchemaPackages.FieldDataType.String), F("Amount", BoldIdp.Domain.SchemaPackages.FieldDataType.Decimal)),
                F("Payment", BoldIdp.Domain.SchemaPackages.FieldDataType.Object, F("Iban", BoldIdp.Domain.SchemaPackages.FieldDataType.String)),
            ]);
            var meta = new BoldIdp.Domain.SchemaPackages.PackageMetadata(new BoldIdp.Domain.SchemaPackages.PackageId("invoice"), new BoldIdp.Domain.SchemaPackages.PackageVersion("1.0.0"),
                new BoldIdp.Domain.SchemaPackages.SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, BoldIdp.Domain.SchemaPackages.SchemaSource.System, true);
            var package = new BoldIdp.Domain.SchemaPackages.SchemaPackage(meta, "Invoice", "Invoice", schema,
                new BoldIdp.Domain.SchemaPackages.ClassifierDefinition(null, null, null, 0.7, null, null), new BoldIdp.Domain.SchemaPackages.SchemaDocumentation());
            return Task.FromResult(new BoldIdp.Application.Exports.ExportMappingResolution(schemaName == "Invoice" ? package : null, null, null, null, null, []));
        }
    }

    [Fact]
    public async Task Existing_table_delivery_uses_only_the_mapped_columns()
    {
        var db = new FakeDb();
        var config = "{\"dbType\":\"SQL Server\",\"server\":\"s\",\"database\":\"d\",\"mode\":\"existing\",\"table\":\"T\",\"schema\":\"dbo\"," +
            "\"columnMap\":\"{\\\"invoiceNumber\\\":\\\"InvoiceNo\\\",\\\"vendorName\\\":\\\"\\\"}\"}";
        var result = await Create(new FakeRest(), new FakeSftp(), db).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase,
            config, "{\"invoiceNumber\":\"A1\",\"vendorName\":\"V\",\"other\":\"x\"}", Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.True(result.Success);
        // Only the chosen column is written to a table Bold IDP does not manage; the others are offered only to a managed table.
        var column = Assert.Single(db.Columns!, c => c.Explicit);
        Assert.Equal(("invoiceNumber", "InvoiceNo"), (column.Source, column.Target));
        // An older "Use existing tables" setting: a missing table is not created.
        Assert.False(db.Write!.Main.CreateIfMissing);
    }

    [Fact]
    public async Task Rest_delivery_sends_the_snapshot_with_the_job_id_as_idempotency_key()
    {
        var rest = new FakeRest();
        var jobId = Guid.NewGuid();
        var result = await Create(rest, new FakeSftp()).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook,
            "{\"url\":\"https://api.example.com/x\",\"method\":\"POST\",\"format\":\"JSON\"}", "{\"invoiceNumber\":\"A1\"}", jobId, Guid.NewGuid(), default);

        Assert.True(result.Success);
        Assert.Equal(jobId.ToString(), rest.Last!.Headers["Idempotency-Key"]);
        Assert.Equal("A1", rest.Last.Payload["invoiceNumber"]);
    }

    [Fact]
    public async Task Sftp_delivery_uses_the_document_id()
    {
        var sftp = new FakeSftp();
        var docId = Guid.NewGuid();
        var result = await Create(new FakeRest(), sftp).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SFTP,
            "{\"host\":\"sftp.example.com\",\"port\":\"22\",\"destDir\":\"/in\"}", "{\"a\":\"b\"}", Guid.NewGuid(), docId, default);

        Assert.True(result.Success);
        Assert.Equal(docId.ToString("N"), sftp.Last!.DocumentId);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public async Task Invalid_payloads_fail_without_sending(string payload)
    {
        var rest = new FakeRest();
        var result = await Create(rest, new FakeSftp()).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, "{}", payload, Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.False(result.Success);
        Assert.Null(rest.Last);
    }

    [Fact]
    public async Task Unsupported_types_fail()
    {
        var result = await Create(new FakeRest(), new FakeSftp()).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SAP, "{}", "{}", Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.False(result.Success);
    }

    // FR-7D.5 / ABBYY FlexiCapture database export: the payload is shaped like the schema; single values go to the main table and each
    // schema table and group to its own table, linked by the document key.
    private static string Cfg(string childTables, string extra = "") =>
        "{\"dbType\":\"SQL Server\",\"mode\":\"create\",\"table\":\"Invoices\",\"linkField\":\"InvoiceNumber\"" + extra + ",\"childTables\":" + System.Text.Json.JsonSerializer.Serialize(childTables) + "}";

    private static async Task<FakeDb> Deliver(string config, string payload, string? schemaName = null)
    {
        var db = new FakeDb();
        var result = await new DestinationOperationsService(new FakeRest(), db, new FakeSftp(), new FakeSchemas())
            .DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, config, payload, Guid.NewGuid(), Guid.NewGuid(), default, schemaName);
        Assert.True(result.Success);
        return db;
    }

    private const string Structured = """
        {"InvoiceNumber":"A-1","TotalAmount":"10.5",
         "LineItems":[{"Description":"Pen","Amount":"3"},{"Description":"Ink","Amount":"7.5"}],
         "Payment":{"Iban":"DE89"}}
        """;

    [Fact]
    public async Task Main_table_gets_only_single_values_typed_by_their_schema_type()
    {
        // A saved format from an older configuration is ignored: the schema type decides.
        var db = await Deliver(Cfg("{}", ",\"columnFormats\":\"{\\\"TotalAmount\\\":\\\"upper\\\"}\""), Structured, "Invoice");
        Assert.Equal(["InvoiceNumber", "TotalAmount"], db.Columns!.Select(c => c.Source));
        Assert.Equal(("decimal(18,4)", "number"), (db.Columns!.Single(c => c.Source == "TotalAmount").Type, db.Columns!.Single(c => c.Source == "TotalAmount").Format));
        Assert.Equal(("nvarchar(500)", (string?)null), (db.Columns!.Single(c => c.Source == "InvoiceNumber").Type, db.Columns!.Single(c => c.Source == "InvoiceNumber").Format));
        // An older "Create tables automatically" setting: its table is treated as managed even without the marker.
        Assert.True(db.Write!.Main.LegacyManaged);
        Assert.True(db.Write!.Main.CreateIfMissing);
        // The schema's LineItems table has no setting: it goes to a default table of its own (not into the main table).
        Assert.Equal(["Invoices_LineItems"], db.Children!.Select(c => c.Table));
    }

    [Fact]
    public async Task Excluded_fields_get_no_column_in_a_new_table()
    {
        var main = await Deliver(Cfg("{}", ",\"excludedFields\":\"[\\\"totalamount\\\"]\""), Structured);
        Assert.Equal(["InvoiceNumber"], main.Columns!.Select(c => c.Source));
        var children = """{"LineItems":{"table":"Lines","keyColumn":"InvoiceNo","columnMap":{"Description":"","Amount":""},"excluded":["Description"]}}""";
        Assert.Equal(["Amount"], (await Deliver(Cfg(children), Structured)).Children!.Single().Columns.Select(c => c.Target));
    }

    [Fact]
    public async Task Each_table_and_group_goes_to_its_own_child_table()
    {
        var children = """
            {"LineItems":{"table":"InvoiceLines","keyColumn":"InvoiceNo","columnMap":{"Description":"Descr","Amount":"LineAmount"}},
             "Payment":{"table":"InvoicePayment","keyColumn":"InvoiceNo","columnMap":{"Iban":"Iban"}}}
            """;
        var db = await Deliver(Cfg(children), Structured, "Invoice");

        var lines = db.Children!.Single(c => c.Table == "InvoiceLines");
        Assert.Equal(("InvoiceNo", (object?)"A-1"), (lines.LinkColumn, lines.LinkValue));
        Assert.Equal(["Descr", "LineAmount"], lines.Columns.Select(c => c.Target));
        Assert.Equal(("number", "decimal(18,4)"), (lines.Columns.Single(c => c.Target == "LineAmount").Format, lines.Columns.Single(c => c.Target == "LineAmount").Type));
        Assert.Equal(["Pen", "Ink"], lines.Rows.Select(r => r["Description"]));
        Assert.Equal("DE89", Assert.Single(db.Children!.Single(c => c.Table == "InvoicePayment").Rows)["Iban"]);
    }

    [Fact]
    public async Task A_child_table_without_a_table_name_or_columns_is_skipped_and_a_missing_key_column_writes_no_key()
    {
        var skipped = """{"LineItems":{"table":"","columnMap":{"Amount":"Amount"}},"Payment":{"table":"POs","columnMap":{}}}""";
        Assert.Empty((await Deliver(Cfg(skipped), Structured)).Children!);
        // A blank column is offered under the field's own name, which only a managed table receives.
        var existingBlank = """{"Payment":{"table":"POs","columnMap":{"Iban":""}}}""";
        var blank = Assert.Single((await Deliver(Cfg(existingBlank).Replace("\"mode\":\"create\"", "\"mode\":\"existing\""), Structured)).Children!);
        Assert.DoesNotContain(blank.Columns, c => c.Explicit);
        Assert.False(blank.CreateIfMissing);
        var keyless = """{"LineItems":{"table":"Lines","columnMap":{"Amount":"Amount"}}}""";
        // A table Bold IDP manages links its rows by IdpDocumentId; someone else's table is refused by the dispatcher without a key.
        Assert.Null((await Deliver(Cfg(keyless), Structured)).Children!.Single().LinkColumn);
    }

    [Fact]
    public async Task New_child_tables_use_the_field_name_for_a_blank_column()
    {
        var children = """{"LineItems":{"table":"Lines","keyColumn":"InvoiceNo","columnMap":{"Description":"","Amount":"LineAmount"},"formats":{"Description":"upper"}}}""";
        var lines = (await Deliver(Cfg(children), Structured)).Children!.Single();
        Assert.Equal(["Description", "LineAmount"], lines.Columns.Select(c => c.Target));
        Assert.Null(lines.Columns.Single(c => c.Target == "Description").Format);
    }

    private const string MappedRest = "{\"url\":\"https://x.test\",\"format\":\"JSON\",\"fieldMappings\":\"{\\\"Invoice\\\":{\\\"InvoiceNumber\\\":{\\\"name\\\":\\\"InvoiceNo\\\"},\\\"Payment\\\":{\\\"exclude\\\":true},\\\"LineItems.Amount\\\":{\\\"format\\\":\\\"number:2\\\"}}}\"}"; // the format is from an older mapping and is ignored

    [Fact]
    public async Task Rest_and_sftp_delivery_apply_the_field_mapping_of_the_documents_schema()
    {
        var rest = new FakeRest();
        var sftp = new FakeSftp();
        var ops = Create(rest, sftp, new FakeDb());
        Assert.True((await ops.DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, MappedRest, Structured, Guid.NewGuid(), Guid.NewGuid(), default, "invoice")).Success);
        Assert.Equal(["InvoiceNo", "TotalAmount", "LineItems"], rest.Last!.Payload.Keys);
        var lines = Assert.IsType<List<object?>>(rest.Last.Payload["LineItems"]);
        Assert.Equal("7.5", ((IReadOnlyDictionary<string, object?>)lines[1]!)["Amount"]);

        var sftpConfig = MappedRest.Replace("\"url\":\"https://x.test\"", "\"host\":\"h\",\"username\":\"u\",\"destDir\":\"/out\"");
        Assert.True((await ops.DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SFTP, sftpConfig, Structured, Guid.NewGuid(), Guid.NewGuid(), default, "Invoice")).Success);
        Assert.Equal(["InvoiceNo", "TotalAmount", "LineItems"], sftp.Last!.Payload.Keys);

        // Another schema has no mapping: its payload is sent unchanged.
        await ops.DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, MappedRest, Structured, Guid.NewGuid(), Guid.NewGuid(), default, "Receipt");
        Assert.Equal(["InvoiceNumber", "TotalAmount", "LineItems", "Payment"], rest.Last!.Payload.Keys);
    }

    [Fact]
    public async Task The_sample_sends_the_previewed_payload_through_the_field_mapping()
    {
        var rest = new FakeRest();
        var ops = Create(rest, new FakeSftp(), new FakeDb());
        var result = await ops.SampleAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, MappedRest, default, Structured, "Invoice");
        Assert.True(result.Success);
        Assert.Equal(["InvoiceNo", "TotalAmount", "LineItems"], rest.Last!.Payload.Keys);

        // Without a previewed payload the fixed sample is sent, as before.
        await ops.SampleAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, "{\"url\":\"https://x.test\"}", default);
        Assert.Equal("INV-SAMPLE-001", rest.Last!.Payload["invoiceNumber"]);
        Assert.False((await ops.SampleAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, MappedRest, default, "{bad", "Invoice")).Success);
    }

    [Fact]
    public async Task Rest_delivery_sends_the_nested_payload()
    {
        var rest = new FakeRest();
        var r = await Create(rest, new FakeSftp(), new FakeDb()).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.RESTWebhook, "{\"url\":\"https://x.test\"}", Structured, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.True(r.Success);
        var lines = Assert.IsType<List<object?>>(rest.Last!.Payload["LineItems"]);
        Assert.Equal("Ink", ((IReadOnlyDictionary<string, object?>)lines[1]!)["Description"]);
    }

    [Fact]
    public async Task New_table_uses_chosen_column_names_matched_to_extracted_names_ignoring_case_and_spaces()
    {
        var db = new FakeDb();
        var ops = new DestinationOperationsService(new FakeRest(), db, new FakeSftp());
        var config = "{\"table\":\"T\",\"mode\":\"create\",\"columnNames\":\"{\\\"invoiceNumber\\\":\\\"INV_NO\\\"}\"}";
        await ops.DeliverAsync(Guid.NewGuid(), BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase, config, "{\"Invoice Number\":\"7\",\"Amount (inr)\":\"5\"}", Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Equal(["INV_NO", "Amount_inr"], db.Columns!.Select(c => c.Target));
    }

    [Fact]
    public async Task One_connection_delivers_each_document_schema_to_its_own_table()
    {
        var db = new FakeDb();
        var ops = new DestinationOperationsService(new FakeRest(), db, new FakeSftp());
        var config = "{\"server\":\"s\",\"database\":\"d\",\"table\":\"Base\",\"schemaMappings\":\"{\\\"Invoice\\\":{\\\"mode\\\":\\\"create\\\",\\\"table\\\":\\\"Invoices\\\"}}\"}";
        var type = BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase;
        await ops.DeliverAsync(Guid.NewGuid(), type, config, "{\"Total\":\"1\"}", Guid.NewGuid(), Guid.NewGuid(), default, "invoice");
        Assert.Equal("Invoices", db.Target!.Table);
        await ops.DeliverAsync(Guid.NewGuid(), type, config, "{\"Total\":\"1\"}", Guid.NewGuid(), Guid.NewGuid(), default, "Purchase Order");
        Assert.Equal("Purchase_Order", db.Target!.Table);
    }
    // ---- one table section -------------------------------------------------------------------------------------

    private static string NewCfg(System.Text.Json.Nodes.JsonObject entry) =>
        new System.Text.Json.Nodes.JsonObject
        {
            ["dbType"] = "SQL Server",
            ["server"] = "s",
            ["database"] = "d",
            ["schema"] = "dbo",
            ["linkField"] = "InvoiceNumber",
            ["schemaMappings"] = new System.Text.Json.Nodes.JsonObject { ["Invoice"] = entry }.ToJsonString(),
        }.ToJsonString();

    [Fact]
    public async Task One_section_writes_chosen_columns_and_offers_the_rest_by_field_name_and_passes_the_document_id()
    {
        var config = NewCfg(new() { ["table"] = "Invoices", ["columnMap"] = """{"InvoiceNumber":"INV_NO"}""", ["excludedFields"] = """["Vendor"]""" });
        var documentId = Guid.NewGuid();
        var db = new FakeDb();
        var result = await new DestinationOperationsService(new FakeRest(), db, new FakeSftp(), new FakeSchemas())
            .DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, config, """{"InvoiceNumber":"A-1","Vendor":"V","TotalAmount":"5"}""", Guid.NewGuid(), documentId, default, "Invoice");

        Assert.True(result.Success);
        Assert.Equal([("InvoiceNumber", "INV_NO", true), ("TotalAmount", "TotalAmount", false)], db.Columns!.Select(c => (c.Source, c.Target, c.Explicit)));
        Assert.True(db.Write!.Main.CreateIfMissing);
        Assert.False(db.Write.Main.LegacyManaged);
        Assert.Equal(documentId.ToString(), db.Write.DocumentId);
        Assert.False(db.Write.DryRun);
    }

    [Fact]
    public async Task A_table_mapped_as_existing_is_not_created_and_child_tables_follow_their_own_setting()
    {
        var children = """{"LineItems":{"table":"Lines","keyColumn":"InvoiceNo","columnMap":{"Amount":"AMT"},"expectExisting":true},"Payment":{"table":"Pay","columnMap":{"Iban":""}}}""";
        var config = NewCfg(new() { ["table"] = "Invoices", ["expectExisting"] = "true", ["childTables"] = children });
        var db = await Deliver(config, Structured, "Invoice");
        Assert.False(db.Write!.Main.CreateIfMissing);
        Assert.False(db.Children!.Single(c => c.Table == "Lines").CreateIfMissing);
        Assert.True(db.Children!.Single(c => c.Table == "Pay").CreateIfMissing);
    }

    [Fact]
    public async Task The_key_value_of_child_rows_may_be_a_number()
    {
        var children = """{"LineItems":{"table":"Lines","keyColumn":"InvoiceNo","columnMap":{"Amount":""}}}""";
        var db = await Deliver(NewCfg(new() { ["table"] = "Invoices", ["childTables"] = children }), """{"InvoiceNumber":1001,"LineItems":[{"Amount":"3"}]}""", "Invoice");
        Assert.Equal("1001", db.Child!.LinkValue);
    }

    [Fact]
    public async Task Older_settings_read_only_the_column_store_of_their_mode()
    {
        // "Create tables automatically" kept names in columnNames; a stale columnMap from the other mode is ignored.
        var create = "{\"mode\":\"create\",\"table\":\"T\",\"columnNames\":\"{\\\"Total\\\":\\\"TOT\\\"}\",\"columnMap\":\"{\\\"Total\\\":\\\"STALE\\\"}\"}";
        Assert.Equal("TOT", (await Deliver(create, """{"Total":"1"}""")).Columns!.Single().Target);
        // "Use existing tables" kept them in columnMap and had no excluded fields; stale columnNames and excludedFields are ignored.
        var existing = "{\"mode\":\"existing\",\"table\":\"T\",\"columnMap\":\"{\\\"Total\\\":\\\"TOT\\\"}\",\"columnNames\":\"{\\\"Total\\\":\\\"STALE\\\"}\",\"excludedFields\":\"[\\\"Total\\\"]\"}";
        var column = (await Deliver(existing, """{"Total":"1"}""")).Columns!.Single();
        Assert.Equal(("TOT", true), (column.Target, column.Explicit));
    }

    [Fact]
    public async Task A_schema_without_a_mapping_gets_a_new_table_that_is_not_treated_as_managed_without_the_marker()
    {
        var config = "{\"server\":\"s\",\"database\":\"d\",\"mode\":\"create\",\"table\":\"Base\",\"schemaMappings\":\"{}\"}";
        var db = await Deliver(config, """{"Total":"1"}""", "Purchase Order");
        Assert.Equal("Purchase_Order", db.Target!.Table);
        Assert.True(db.Write!.Main.CreateIfMissing);
        Assert.False(db.Write.Main.LegacyManaged);
    }

    [Fact]
    public async Task The_database_sample_is_a_dry_run_of_the_previewed_document()
    {
        var db = new FakeDb();
        var ops = new DestinationOperationsService(new FakeRest(), db, new FakeSftp(), new FakeSchemas());
        var config = NewCfg(new() { ["table"] = "Invoices", ["childTables"] = """{"LineItems":{"table":"Lines","keyColumn":"InvoiceNo","columnMap":{"Amount":""}}}""" });
        Assert.True((await ops.SampleAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, config, default, Structured, "Invoice")).Success);
        Assert.True(db.Write!.DryRun);
        Assert.Null(db.Write.DocumentId);
        Assert.Equal("Invoices", db.Target!.Table);
        Assert.Equal(2, db.Child!.Rows.Count);
        Assert.Equal("decimal(18,4)", db.Columns!.Single(c => c.Source == "TotalAmount").Type);

        // Without a previewed document the fixed sample is checked.
        await ops.SampleAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, "{\"table\":\"T\"}", default);
        Assert.True(db.Write!.DryRun);
        Assert.Contains(db.Columns!, c => c.Source == "invoiceNumber");
    }

    [Fact]
    public async Task Inspection_reads_the_main_table_and_every_named_child_table_of_the_schema()
    {
        var db = new FakeDb();
        db.Tables["Invoices"] = new DatabaseTableInfo("Invoices", true, true, [new DatabaseColumnInfo("INV_NO", "nvarchar", false, true, false, false)]);
        var config = NewCfg(new() { ["table"] = "Invoices", ["childTables"] = """{"LineItems":{"table":"Lines","columnMap":{}},"Payment":{"table":"","columnMap":{}}}""" });
        var inspection = await new DestinationOperationsService(new FakeRest(), db, new FakeSftp()).InspectAsync(Guid.NewGuid(), config, "Invoice", default);
        Assert.True(inspection.Main.Managed);
        Assert.Equal("INV_NO", inspection.Main.Columns.Single().Name);
        var lines = Assert.Single(inspection.Children);
        Assert.Equal(("LineItems", false), (lines.Key, lines.Value.Exists));
    }

    [Fact]
    public async Task Confirmed_structure_changes_go_to_the_connection_of_the_destination()
    {
        var db = new FakeDb();
        var ops = new DestinationOperationsService(new FakeRest(), db, new FakeSftp());
        var changes = new[] { new DatabaseSchemaChange("renameColumn", "Invoices", "Vendor", "Supplier"), new DatabaseSchemaChange("manage", "Legacy") };
        Assert.True((await ops.ApplyDatabaseChangesAsync(Guid.NewGuid(), "{\"server\":\"s\",\"database\":\"d\",\"schema\":\"fin\"}", changes, default)).Success);
        Assert.Equal(changes, db.Applied);
        Assert.Equal("fin", db.Target!.Schema);
        Assert.True((await ops.ApplyDatabaseChangesAsync(Guid.NewGuid(), "{}", [], default)).Success);
    }

    [Fact]
    public async Task A_schema_table_nobody_set_up_goes_to_a_table_of_its_own_and_a_blank_table_name_still_skips_it()
    {
        // The schema has a LineItems table; the mapping never had child-table settings (the schema was never opened in the destination).
        var db = await Deliver(NewCfg(new() { ["table"] = "Receipt_Processing" }), Structured, "Invoice");
        var lines = Assert.Single(db.Children!);
        Assert.Equal("Receipt_Processing_LineItems", lines.Table);
        Assert.Null(lines.LinkColumn);
        Assert.True(lines.CreateIfMissing);
        Assert.Equal(["Description", "Amount"], lines.Columns.Select(c => c.Source));
        Assert.Equal(2, lines.Rows.Count);

        var skipped = await Deliver(NewCfg(new() { ["table"] = "Receipt_Processing", ["childTables"] = """{"LineItems":{"table":"","columnMap":{}}}""" }), Structured, "Invoice");
        Assert.Empty(skipped.Children!);
        Assert.Equal("Invoices_Accounts_Transactions", DestinationOperationsService.DefaultChildTableName("Invoices", "Accounts.Transactions"));
    }

    [Fact]
    public void Two_database_destinations_may_not_write_one_table()
    {
        static string Db(string server, string table, string? child = null) => new System.Text.Json.Nodes.JsonObject
        {
            ["dbType"] = "PostgreSQL",
            ["server"] = server,
            ["database"] = "Destination",
            ["schema"] = "public",
            ["schemaMappings"] = new System.Text.Json.Nodes.JsonObject
            {
                ["Invoice Processing"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["table"] = table,
                    ["childTables"] = child is null ? "{}" : $"{{\"LineItems\":{{\"table\":\"{child}\",\"columnMap\":{{}}}}}}",
                },
            }.ToJsonString(),
        }.ToJsonString();

        var other = new[] { ("BoldIDP database", Db("localhost:5432", "Invoice_Processing", "Invoice_Processing_LineItems")) };
        const string message = "Same database already added in the destination. Two destinations writing one table would duplicate or replace each other's rows: Choose another database.";
        Assert.Equal(message, DestinationOperationsService.TableClash(Db("LOCALHOST:5432", "invoice_processing"), other));
        Assert.Equal(message, DestinationOperationsService.TableClash(Db("localhost:5432", "Other", "Invoice_Processing_LineItems"), other));
        Assert.Null(DestinationOperationsService.TableClash(Db("localhost:5432", "Other"), other));
        Assert.Null(DestinationOperationsService.TableClash(Db("otherhost", "Invoice_Processing"), other));
    }
}



public class DatabaseTargetConfigTests
{
    [Fact]
    public void Windows_authentication_and_trust_certificate_are_read_for_sql_server_only()
    {
        var sql = DestinationOperationsService.DbTarget(DestinationOperationsService.ParseConfig("{\"dbType\":\"SQL Server\",\"authMode\":\"windows\",\"trustServerCertificate\":\"true\"}"));
        Assert.True(sql.IntegratedSecurity);
        Assert.True(sql.TrustServerCertificate);
        var pg = DestinationOperationsService.DbTarget(DestinationOperationsService.ParseConfig("{\"dbType\":\"PostgreSQL\",\"authMode\":\"windows\"}"));
        Assert.False(pg.IntegratedSecurity);
        Assert.False(DestinationOperationsService.DbTarget(DestinationOperationsService.ParseConfig("{}")).IntegratedSecurity);
    }
}

public class ColumnNameTests
{
    [Fact]
    public void Field_names_become_safe_unique_column_names()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Invoice_Number", DestinationOperationsService.UniqueColumnName("Invoice Number", used));
        Assert.Equal("Amount_2", DestinationOperationsService.UniqueColumnName("Amount (2)", used));
        Assert.Equal("Invoice_Number_2", DestinationOperationsService.UniqueColumnName("Invoice-Number", used));
        Assert.Equal("F_1st", DestinationOperationsService.UniqueColumnName("1st", used));
        Assert.True(BoldIdp.Infrastructure.Integrations.DatabaseDestinationDispatcher.IsValidIdentifier(DestinationOperationsService.UniqueColumnName("Ship To / Address", used)));
    }
}
