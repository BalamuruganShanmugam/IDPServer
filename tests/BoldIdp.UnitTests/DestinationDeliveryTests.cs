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
        public DatabaseChildTable? Child;
        public bool AddMissing;
        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new DatabaseOperationResult(true, "ok"));
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DatabaseColumn>>([]);
        public Task<DatabaseOperationResult> InsertAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<ColumnMapping> columns, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default, bool addMissingColumns = false, DatabaseChildTable? child = null)
        {
            Columns = columns;
            Target = target;
            Child = child;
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

    [Fact]
    public async Task Database_delivery_sends_formats_line_items_and_auto_columns()
    {
        var db = new FakeDb();
        var sut = Create(new FakeRest(), new FakeSftp(), db);
        var cfg = "{\"dbType\":\"SQL Server\",\"mode\":\"create\",\"addMissingColumns\":\"true\",\"columnFormats\":\"{\\\"totalAmount\\\":\\\"number:2\\\"}\","
            + "\"lineItemsTable\":\"InvoiceLines\",\"lineItemsMap\":\"{\\\"description\\\":\\\"Description\\\",\\\"amount\\\":\\\"Amount\\\"}\",\"linkField\":\"invoiceNumber\"}";
        var payload = "{\"invoiceNumber\":\"A-1\",\"totalAmount\":\"10.5\",\"lineItems\":\"[{\\\"description\\\":\\\"Pen\\\",\\\"amount\\\":\\\"3\\\"},{\\\"description\\\":\\\"Ink\\\",\\\"amount\\\":\\\"7.5\\\"}]\"}";
        var r = await sut.DeliverAsync(Guid.NewGuid(), BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase, cfg, payload, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.True(r.Success);
        Assert.True(db.AddMissing);
        Assert.Equal("decimal(18,2)", db.Columns!.Single(c => c.Source == "totalAmount").Type);
        Assert.Equal("number:2", db.Columns!.Single(c => c.Source == "totalAmount").Format);
        Assert.Equal("InvoiceLines", db.Child!.Table);
        Assert.Equal("A-1", db.Child.LinkValue);
        Assert.Equal(2, db.Child.Rows.Count);
    }

    [Fact]
    public async Task Database_delivery_builds_child_rows_from_repeated_numbered_fields()
    {
        var db = new FakeDb();
        var sut = Create(new FakeRest(), new FakeSftp(), db);
        var cfg = "{\"dbType\":\"SQL Server\",\"mode\":\"create\",\"lineItemsTable\":\"InvoiceLines\",\"lineItemsKey\":\"InvoiceNo\",\"linkField\":\"invoiceNumber\",\"lineItemsMap\":\"{\\\"description\\\":\\\"Description\\\",\\\"amount\\\":\\\"Amount\\\"}\"}";
        var payload = "{\"invoiceNumber\":\"A-1\",\"Description\":\"Pen\",\"Description (2)\":\"Ink\",\"Amount\":\"3\",\"Amount (2)\":\"7.5\"}";
        var r = await sut.DeliverAsync(Guid.NewGuid(), BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase, cfg, payload, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.True(r.Success);
        Assert.Equal(2, db.Child!.Rows.Count);
        Assert.Equal("Ink", db.Child.Rows[1]["description"]);
        Assert.Equal("7.5", db.Child.Rows[1]["amount"]);
        Assert.Equal("A-1", db.Child.LinkValue);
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
