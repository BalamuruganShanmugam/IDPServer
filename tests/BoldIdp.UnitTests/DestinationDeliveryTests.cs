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
    // schema table, group and multiple-items field to its own table, linked by the document key; nested rows also carry their item number.
    private static string Cfg(string childTables, string extra = "") =>
        "{\"dbType\":\"SQL Server\",\"mode\":\"create\",\"table\":\"Invoices\",\"linkField\":\"InvoiceNumber\"" + extra + ",\"childTables\":" + System.Text.Json.JsonSerializer.Serialize(childTables) + "}";

    private static async Task<FakeDb> Deliver(string config, string payload)
    {
        var db = new FakeDb();
        var result = await Create(new FakeRest(), new FakeSftp(), db).DeliverAsync(Guid.NewGuid(), IntegrationDestinationType.SqlDatabase, config, payload, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.True(result.Success);
        return db;
    }

    private const string Structured = """
        {"InvoiceNumber":"A-1","TotalAmount":"10.5",
         "PoNumbers":["PO-1","PO-2"],
         "LineItems":[{"Description":"Pen","Amount":"3"},{"Description":"Ink","Amount":"7.5"}],
         "Payment":{"Iban":"DE89"},
         "Accounts":[{"AccountNumber":"111","Transactions":[{"Date":"2026-01-01"},{"Date":"2026-01-02"}]},
                     {"AccountNumber":"222","Transactions":[{"Date":"2026-02-01"}]}]}
        """;

    [Fact]
    public async Task Main_table_gets_only_single_values_and_keeps_formats()
    {
        var db = await Deliver(Cfg("{}", ",\"addMissingColumns\":\"true\",\"columnFormats\":\"{\\\"TotalAmount\\\":\\\"number:2\\\"}\""), Structured);
        Assert.Equal(["InvoiceNumber", "TotalAmount"], db.Columns!.Select(c => c.Source));
        Assert.Equal("decimal(18,2)", db.Columns!.Single(c => c.Source == "TotalAmount").Type);
        Assert.True(db.AddMissing);
        Assert.Empty(db.Children!);
    }

    [Fact]
    public async Task Each_table_list_and_group_goes_to_its_own_child_table()
    {
        var children = """
            {"LineItems":{"table":"InvoiceLines","keyColumn":"InvoiceNo","columnMap":{"Description":"Descr","Amount":"LineAmount"},"formats":{"Amount":"number:2"}},
             "PoNumbers":{"table":"InvoicePOs","keyColumn":"InvoiceNo","columnMap":{"PoNumbers":"PoNumber"}},
             "Payment":{"table":"InvoicePayment","keyColumn":"InvoiceNo","columnMap":{"Iban":"Iban"}}}
            """;
        var db = await Deliver(Cfg(children), Structured);

        var lines = db.Children!.Single(c => c.Table == "InvoiceLines");
        Assert.Equal(("InvoiceNo", (object?)"A-1"), (lines.LinkColumn, lines.LinkValue));
        Assert.Equal(["Descr", "LineAmount"], lines.Columns.Select(c => c.Target));
        Assert.Equal("number:2", lines.Columns.Single(c => c.Target == "LineAmount").Format);
        Assert.Equal(["Pen", "Ink"], lines.Rows.Select(r => r["Description"]));
        Assert.Equal(["PO-1", "PO-2"], db.Children!.Single(c => c.Table == "InvoicePOs").Rows.Select(r => r["PoNumbers"]));
        Assert.Equal("DE89", Assert.Single(db.Children!.Single(c => c.Table == "InvoicePayment").Rows)["Iban"]);
    }

    [Fact]
    public async Task A_repeating_group_and_its_nested_table_link_rows_by_item_number_as_in_abbyy()
    {
        var children = """
            {"Accounts":{"table":"Accounts","keyColumn":"InvoiceNo","columnMap":{"AccountNumber":"AccountNumber"},"itemColumn":"AccountItem"},
             "Accounts.Transactions":{"table":"AccountTransactions","keyColumn":"InvoiceNo","columnMap":{"Date":"TxnDate"},"itemColumn":"AccountItem"}}
            """;
        var db = await Deliver(Cfg(children), Structured);

        var accounts = db.Children!.Single(c => c.Table == "Accounts");
        Assert.Contains(accounts.Columns, c => c is { Target: "AccountItem", Type: "int" });
        Assert.Equal([("111", 1), ("222", 2)], accounts.Rows.Select(r => ((string)r["AccountNumber"]!, (int)r[accounts.Columns.Single(c => c.Target == "AccountItem").Source]!)));

        var txns = db.Children!.Single(c => c.Table == "AccountTransactions");
        var item = txns.Columns.Single(c => c.Target == "AccountItem").Source;
        Assert.Equal([("2026-01-01", 1), ("2026-01-02", 1), ("2026-02-01", 2)], txns.Rows.Select(r => ((string)r["Date"]!, (int)r[item]!)));
    }

    [Fact]
    public async Task A_child_table_without_a_table_name_or_columns_is_skipped_and_a_missing_key_column_is_DocumentKey()
    {
        var skipped = """{"LineItems":{"table":"","columnMap":{"Amount":"Amount"}},"PoNumbers":{"table":"POs","columnMap":{"PoNumbers":""}}}""";
        Assert.Empty((await Deliver(Cfg(skipped), Structured)).Children!);
        var keyless = """{"LineItems":{"table":"Lines","columnMap":{"Amount":"Amount"}}}""";
        Assert.Equal("DocumentKey", (await Deliver(Cfg(keyless), Structured)).Children!.Single().LinkColumn);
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
