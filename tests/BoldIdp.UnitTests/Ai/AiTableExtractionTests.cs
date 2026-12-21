using System.Security.Cryptography;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Domain.Ai;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Ai;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

/// <summary>Line items: which tables are asked for, the request, and how rows are grounded, checked and saved.</summary>
public sealed class AiTableExtractionTests
{
    // Row 3's amount is wrong on purpose: 5 x 50.00 is 250.00, not 300.00.
    private static readonly NormalizedExtractionResult Normalized = new(
        "Invoice INV234", null,
        [new NormalizedTable(1, [
            Row("Item", "Qty", "Rate", "Amount"),
            Row("Paper", "10", "250.00", "2,500.00"),
            Row("Pens", "5", "50.00", "300.00"),
        ])],
        null, null, pages: [new NormalizedPageInfo(1, 750, 1050)]);

    private static readonly NormalizedExtractionResult NoTables = new("Invoice INV234", null, [], null, null, pages: [new NormalizedPageInfo(1, 750, 1050)]);

    private static NormalizedTableRow Row(params string[] cells) =>
        new(cells.Select((text, column) => new NormalizedTableCell(text, column, bounds: [100 + column * 150, 500, 120, 20])));

    private static FieldDefinition Field(string name, FieldDataType type, int order, bool required = false, IReadOnlyList<FieldDefinition>? children = null) =>
        new(name, type, required, null, order, children: children);

    private static SchemaDefinition Schema(bool tableRequired = false) => new("Invoice", "Invoice",
    [
        Field("InvoiceNumber", FieldDataType.String, 1),
        Field("LineItems", FieldDataType.Table, 2, tableRequired, children:
        [
            Field("Description", FieldDataType.String, 1),
            Field("Qty", FieldDataType.Number, 2),
            Field("Rate", FieldDataType.Decimal, 3),
            Field("Amount", FieldDataType.Decimal, 4),
        ]),
    ]);

    private readonly InMemoryAiSettingsRepository _settings = new();
    private readonly FakeAiClient _client = new();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));
    private readonly AiFieldExtractionService _service;

    public AiTableExtractionTests()
    {
        var tenant = new DefaultTenantProvider();
        var clock = new FixedAiClock();
        var variables = new InMemoryEnvironmentVariableRepository();
        var settingsService = new AiSettingsService(_settings, variables, _protector, new SecretResolver(variables, _protector), _client,
            new AdminAuditLog(new InMemoryAdminAuditEventRepository(), tenant, clock, NullLogger<AdminAuditLog>.Instance), tenant, clock);
        var invoker = new AiInvoker(_settings, settingsService, _client, new AiUsageService(new InMemoryAiUsageRepository(), tenant, clock), tenant);
        _service = new AiFieldExtractionService(invoker);
        _settings.SaveAsync(new TenantAiSettings
        {
            TenantId = DefaultTenant.Id,
            Enabled = true,
            Provider = AiProvider.OpenRouter,
            BaseUrl = "https://openrouter.ai/api/v1",
            Model = "vendor/model",
            EncryptedApiKey = _protector.Protect("sk"),
        }).GetAwaiter().GetResult();
    }

    private static ExtractedField Found(string name, string value, decimal confidence = 0.95m) =>
        new() { Name = name, Value = value, Confidence = confidence, Source = "Syncfusion" };

    private static DocumentContext Document(params ExtractedField[] fields) => new()
    {
        ExtractionResult = new ExtractionResult(Guid.NewGuid(), "Syncfusion", fields.GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.First().Value), fields.ToList()),
    };

    /// <summary>An answer with no header fields and one table: each row is (value, source) per column.</summary>
    private static string TableAnswer(params (string? Value, string? Source)[][] rows) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["t1"] = new
        {
            rows = rows.Select(r => r.Select((cell, c) => (Key: $"c{c + 1}", cell)).ToDictionary(x => x.Key, x => new { value = x.cell.Value, source = x.cell.Source })),
        },
    });

    private static readonly (string?, string?)[] PaperRow = [("Paper", "T1.R2.C1"), ("10", "T1.R2.C2"), ("250.00", "T1.R2.C3"), ("2,500.00", "T1.R2.C4")];
    private static readonly (string?, string?)[] PensRow = [("Pens", "T1.R3.C1"), ("5", "T1.R3.C2"), ("50.00", "T1.R3.C3"), ("300.00", "T1.R3.C4")];

    private Task<AiExtractionOutcome> RunAsync(DocumentContext document, SchemaDefinition? schema = null, NormalizedExtractionResult? normalized = null) =>
        _service.RunAsync(document, schema ?? Schema(), normalized ?? Normalized, _ => Task.FromResult<IReadOnlyList<OcrTextLine>>([]));

    private static ExtractedField Cell(DocumentContext d, string name) => Assert.Single(d.ExtractionResult!.DetailedFields, f => f.Name == name);

    [Fact]
    public async Task An_empty_table_is_asked_for_with_its_columns()
    {
        _client.Returns(AiCompletionResult.Ok(TableAnswer(), 1, 1));

        await RunAsync(Document(Found("InvoiceNumber", "INV234")));

        var request = Assert.Single(_client.Calls).Request;
        Assert.DoesNotContain("Fields to find", request.Input);
        Assert.Contains("t1: Line Items (table LineItems)", request.Input);
        Assert.Contains("  c2: Qty (a number or amount)", request.Input);
        Assert.Contains("[T1.R3.C4] 300.00", request.Input);
        using var schema = JsonDocument.Parse(request.JsonSchema);
        Assert.Equal(new[] { "t1" }, schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
        var items = schema.RootElement.GetProperty("properties").GetProperty("t1").GetProperty("properties").GetProperty("rows").GetProperty("items");
        Assert.Equal(new[] { "c1", "c2", "c3", "c4" }, items.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.False(items.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task Rows_are_added_with_their_cell_boxes_and_a_wrong_amount_goes_to_review()
    {
        var document = Document(Found("InvoiceNumber", "INV234"));
        _client.Returns(AiCompletionResult.Ok(TableAnswer(PaperRow, PensRow), 1, 1));

        var outcome = await RunAsync(document);

        Assert.Equal(AiExtractionStatus.Completed, outcome.Status);
        Assert.Equal(8, outcome.Filled);
        Assert.Equal("Paper", Cell(document, "LineItems[1].Description").Value);
        Assert.Equal("2,500.00", Cell(document, "LineItems[1].Amount").Value);
        Assert.Equal(0.95m, Cell(document, "LineItems[1].Amount").Confidence);
        Assert.Equal(AiFieldExtractionService.AiSource, Cell(document, "LineItems[2].Qty").Source);
        Assert.NotNull(Cell(document, "LineItems[2].Qty").LocationMetadata);
        // 5 x 50.00 is not 300.00: the amount is kept but capped, so the row goes to review.
        Assert.Equal(0.50m, Cell(document, "LineItems[2].Amount").Confidence);
        Assert.Equal(0.95m, Cell(document, "LineItems[2].Rate").Confidence);
        var history = Assert.Single(document.AuditTrail);
        Assert.Equal("2", history.Metadata!["rowsAdded"]);
        Assert.DoesNotContain(history.Metadata.Values, v => v.Contains("Paper"));
    }

    [Fact]
    public async Task An_invented_cell_is_rejected_and_the_rest_of_the_row_kept()
    {
        var document = Document(Found("InvoiceNumber", "INV234"));
        _client.Returns(AiCompletionResult.Ok(TableAnswer([("Paper", "T1.R2.C1"), ("12", "T1.R2.C2"), ("250.00", "T1.R2.C3"), (null, null)]), 1, 1));

        var outcome = await RunAsync(document);

        Assert.Equal(1, outcome.Rejected);
        Assert.Equal("Paper", Cell(document, "LineItems[1].Description").Value);
        Assert.DoesNotContain(document.ExtractionResult!.DetailedFields, f => f.Name == "LineItems[1].Qty");
    }

    [Fact]
    public async Task A_table_the_rules_read_confidently_is_not_sent()
    {
        var outcome = await RunAsync(Document(Found("InvoiceNumber", "INV234"),
            Found("LineItems[1].Description", "Paper"), Found("LineItems[1].Qty", "10"), Found("LineItems[1].Rate", "250.00"), Found("LineItems[1].Amount", "2,500.00")));

        Assert.Equal(AiExtractionStatus.NotRun, outcome.Status);
        Assert.Empty(_client.Calls);
    }

    [Fact]
    public async Task An_optional_table_is_not_asked_for_when_the_document_has_no_table()
    {
        var outcome = await RunAsync(Document(Found("InvoiceNumber", "INV234")), normalized: NoTables);

        Assert.Equal(AiExtractionStatus.NotRun, outcome.Status);
        Assert.Empty(_client.Calls);

        _client.Returns(AiCompletionResult.Ok(TableAnswer(), 1, 1));
        await RunAsync(Document(Found("InvoiceNumber", "INV234")), Schema(tableRequired: true), NoTables);
        Assert.Single(_client.Calls);
    }

    [Fact]
    public async Task Weak_cells_are_filled_when_the_rows_line_up_and_confident_cells_are_kept()
    {
        var document = Document(Found("InvoiceNumber", "INV234"),
            Found("LineItems[1].Description", "Paper"), Found("LineItems[1].Qty", "10"), Found("LineItems[1].Rate", "250.00"), Found("LineItems[1].Amount", "2,500.00"),
            Found("LineItems[2].Description", "Pns", 0.40m), Found("LineItems[2].Qty", "5"), Found("LineItems[2].Rate", "50.00"));
        _client.Returns(AiCompletionResult.Ok(TableAnswer(PaperRow, PensRow), 1, 1));

        var outcome = await RunAsync(document);

        Assert.Equal(2, outcome.Filled);
        Assert.Equal("Pens", Cell(document, "LineItems[2].Description").Value);
        Assert.Equal("300.00", Cell(document, "LineItems[2].Amount").Value);
        Assert.Equal("Syncfusion", Cell(document, "LineItems[1].Amount").Source);
        Assert.Equal("0", Assert.Single(document.AuditTrail).Metadata!["rowsAdded"]);
    }

    [Fact]
    public async Task Nothing_changes_when_the_AI_rows_do_not_line_up_with_the_rules_rows()
    {
        var document = Document(Found("InvoiceNumber", "INV234"), Found("LineItems[1].Description", "Pns", 0.40m));
        _client.Returns(AiCompletionResult.Ok(TableAnswer(PaperRow, PensRow), 1, 1));

        var outcome = await RunAsync(document);

        Assert.Equal(AiExtractionStatus.Completed, outcome.Status);
        Assert.Equal(0, outcome.Filled);
        Assert.Equal("Pns", Cell(document, "LineItems[1].Description").Value);
        Assert.DoesNotContain(document.ExtractionResult!.DetailedFields, f => f.Name.StartsWith("LineItems[2]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Header_fields_and_tables_go_in_one_request()
    {
        var document = Document();
        _client.Returns(AiCompletionResult.Ok("""{"f1":{"value":"INV234","source":null},"t1":{"rows":[]}}""", 1, 1));

        await RunAsync(document);

        var request = Assert.Single(_client.Calls).Request;
        Assert.Contains("f1: Invoice Number", request.Input);
        Assert.Contains("t1: Line Items", request.Input);
        using var schema = JsonDocument.Parse(request.JsonSchema);
        Assert.Equal(new[] { "f1", "t1" }, schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Theory]
    [InlineData("10", "250.00", "2,500.00", true)]
    [InlineData("3", "33.33", "100.00", true)]
    [InlineData("5", "50.00", "300.00", false)]
    [InlineData("5", null, "300.00", null)]
    public void Row_check_is_quantity_times_rate_within_one(string? qty, string? rate, string? amount, bool? expected) =>
        Assert.Equal(expected, AiTableExtraction.RowMatches(qty, rate, amount));

    [Fact]
    public void Row_marks_are_removed_from_stored_names()
    {
        Assert.Equal("LineItems.AccountNumber", AiTableExtraction.WithoutRowMarks("LineItems[2].AccountNumber"));
        Assert.Equal("Amount", AiTableExtraction.WithoutRowMarks("Amount (3)"));
    }
}
