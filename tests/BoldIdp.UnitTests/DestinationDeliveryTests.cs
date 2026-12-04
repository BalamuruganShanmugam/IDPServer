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
        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }
    }

    private sealed class FakeSftp : ISftpDestinationDispatcher
    {
        public SftpDeliveryRequest? Last;
        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new SftpResult(true, "ok", []));
        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new SftpResult(true, "sent", ["a.json"]));
        }
    }

    private sealed class FakeDb : IDatabaseDestinationDispatcher
    {
        public IReadOnlyList<ColumnMapping>? Columns;
        public DatabaseTarget? Target;
        public DatabaseChildTable? Child => Children?.FirstOrDefault();
        public IReadOnlyList<DatabaseChildTable>? Children;
        public bool AddMissing;
        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new DatabaseOperationResult(true, "ok"));
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DatabaseColumn>>([]);
        public Task<DatabaseOperationResult> InsertAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<ColumnMapping> columns, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default, bool addMissingColumns = false, IReadOnlyList<DatabaseChildTable>? children = null)
        {
            Columns = columns;
            Target = target;
            Children = children;
            AddMissing = addMissingColumns;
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
        var column = Assert.Single(db.Columns!);
        Assert.Equal(("invoiceNumber", "InvoiceNo"), (column.Source, column.Target));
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
        // Create Tables mode owns its table: columns for fields added to the schema later are added on delivery.
        Assert.True(db.AddMissing);
        Assert.Empty(db.Children!);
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
    public async Task A_child_table_without_a_table_name_or_columns_is_skipped_and_a_missing_key_column_is_DocumentKey()
    {
        var skipped = """{"LineItems":{"table":"","columnMap":{"Amount":"Amount"}},"Payment":{"table":"POs","columnMap":{}}}""";
        Assert.Empty((await Deliver(Cfg(skipped), Structured)).Children!);
        var existingBlank = """{"Payment":{"table":"POs","columnMap":{"Iban":""}}}""";
        Assert.Empty((await Deliver(Cfg(existingBlank).Replace("\"mode\":\"create\"", "\"mode\":\"existing\""), Structured)).Children!);
        var keyless = """{"LineItems":{"table":"Lines","columnMap":{"Amount":"Amount"}}}""";
        Assert.Equal("DocumentKey", (await Deliver(Cfg(keyless), Structured)).Children!.Single().LinkColumn);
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
