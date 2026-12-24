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

/// <summary>
/// Work item 0001: an AI value that is in the document but belongs somewhere else is left out. The documents here are invented; the rules
/// know only the meaning of a field and the labels printed in the document.
/// </summary>
public sealed class AiValuePlacementTests
{
    private readonly FakeAiClient _client = new();
    private readonly AiFieldExtractionService _service;
    private NormalizedExtractionResult? _tables;
    private readonly List<ExtractedField> _header = [];

    public AiValuePlacementTests()
    {
        var tenant = new DefaultTenantProvider();
        var clock = new FixedAiClock();
        var variables = new InMemoryEnvironmentVariableRepository();
        var settings = new InMemoryAiSettingsRepository();
        var protector = new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32));
        var settingsService = new AiSettingsService(settings, variables, protector, new SecretResolver(variables, protector), _client,
            new AdminAuditLog(new InMemoryAdminAuditEventRepository(), tenant, clock, NullLogger<AdminAuditLog>.Instance), tenant, clock);
        _service = new AiFieldExtractionService(new AiInvoker(settings, settingsService, _client, new AiUsageService(new InMemoryAiUsageRepository(), tenant, clock), tenant));
        settings.SaveAsync(new TenantAiSettings
        {
            TenantId = DefaultTenant.Id,
            Enabled = true,
            Provider = AiProvider.OpenAI,
            Model = "m",
            EncryptedApiKey = protector.Protect("sk"),
        }).GetAwaiter().GetResult();
    }

    // ---- item code, quantity and unit price ---------------------------------------------------------------------

    [Theory]
    [InlineData("Garden Hose 20 m", "Garden Hose 20 m")] // the description again
    [InlineData("Garden Hose", "Garden Hose 20 m")]
    [InlineData("1", "Garden Hose 20 m")]               // the line number
    [InlineData("4.00", "Garden Hose 20 m")]            // the quantity
    [InlineData("€12.50", "Garden Hose 20 m")]
    public async Task What_is_not_a_code_is_not_an_item_code(string code, string description)
    {
        var row = await RowAsync((code, description, "4.00", "12.50", "50.00"));

        Assert.False(row.ContainsKey("ItemCode"), row.GetValueOrDefault("ItemCode"));
        Assert.Equal(description, row["Description"]);
        Assert.Equal("12.50", row["UnitPrice"]);
    }

    [Theory]
    [InlineData("GH-20")]
    [InlineData("884512")]
    [InlineData("HOSE")]
    [InlineData("GH 20")]
    public async Task A_real_item_code_is_kept(string code) =>
        Assert.Equal(code, (await RowAsync((code, "Garden Hose 20 m", "4", "12.50", "50.00")))["ItemCode"]);

    [Fact]
    public async Task Line_numbers_are_not_item_codes_also_when_one_was_read_wrong()
    {
        var rows = await RowsAsync(("1", "Rake", "2", "8.00", "16.00"), ("Z", "Spade", "1", "9.50", "9.50"), ("3", "Hoe", "3", "7.00", "21.00"));

        Assert.All(rows, r => Assert.False(r.ContainsKey("ItemCode")));
        Assert.Equal(["Rake", "Spade", "Hoe"], rows.Select(r => r["Description"]));
    }

    [Fact]
    public async Task The_line_total_is_not_the_unit_price()
    {
        Assert.False((await RowAsync((null, "Oat bar", "3", "6.00", "6.00"))).ContainsKey("UnitPrice"));
        Assert.False((await RowAsync((null, "Oat bar", null, "6.00", "6.00"))).ContainsKey("UnitPrice")); // the number of units is not known
        Assert.Equal("6.00", (await RowAsync((null, "Oat bar", "1", "6.00", "6.00")))["UnitPrice"]);
        Assert.Equal("6.00", (await RowAsync((null, "Oat bar", "3", "6.00", "6.00")))["Amount"]);
    }

    [Fact]
    public async Task An_amount_of_money_is_not_a_quantity()
    {
        Assert.False((await RowAsync((null, "Oat bar", "£6.00", null, "£6.00"))).ContainsKey("Quantity"));
        Assert.False((await RowAsync((null, "Oat bar", "6.00", null, "6.00"))).ContainsKey("Quantity"));
        Assert.Equal("5", (await RowAsync((null, "Oat bar", "5", "5.00", "25.00")))["Quantity"]);
        Assert.Equal("5", (await RowAsync((null, "Oat bar", "5", "1.00", "5.00")))["Quantity"]);
    }

    [Fact]
    public async Task Prices_that_add_up_to_the_total_of_the_document_are_line_totals()
    {
        _header.Add(new ExtractedField { Name = "SubtotalAmount", Value = "$27.50", Confidence = 0.95m });
        var rows = await RowsAsync((null, "Rope", "2", "$18.00", null), (null, "Hook", "1", "$9.50", null));

        Assert.Equal(["$18.00", "$9.50"], rows.Select(r => r["Amount"]));
        Assert.All(rows, r => Assert.False(r.ContainsKey("UnitPrice")));
    }

    [Fact]
    public async Task Prices_that_do_not_add_up_to_a_total_stay_unit_prices()
    {
        _header.Add(new ExtractedField { Name = "SubtotalAmount", Value = "$45.50", Confidence = 0.95m });
        var rows = await RowsAsync((null, "Rope", "2", "$18.00", null), (null, "Hook", "1", "$9.50", null));

        Assert.Equal(["$18.00", "$9.50"], rows.Select(r => r["UnitPrice"]));
        Assert.All(rows, r => Assert.False(r.ContainsKey("Amount")));
    }

    [Fact]
    public async Task The_request_asks_for_every_row_also_when_a_cell_is_doubtful()
    {
        await RowAsync((null, "Rope", "2", "18.00", "36.00"));

        Assert.Contains("never leave out the row", Assert.Single(_client.Calls).Request.Input);
    }

    [Fact]
    public async Task A_number_is_not_a_description()
    {
        var row = await RowAsync((null, "10", "10", "9.00", "90.00"));

        Assert.False(row.ContainsKey("Description"));
        Assert.Equal("10", row["Quantity"]);
        Assert.Equal("7Up", (await RowAsync((null, "7Up", "10", "9.00", "90.00")))["Description"]);
    }

    // ---- vendor and customer ------------------------------------------------------------------------------------

    private static readonly OcrTextLine[] CustomerOnly =
    [
        Line("TAX INVOICE", 400, 20), Line("BILL TO", 50, 100), Line("Invoice No: 77", 600, 100), Line("Harbour Bakery", 50, 130),
        Line("9 Quay Road", 50, 160), Line("Due: 03/04/2026", 600, 160), Line("Galway, H91 AB12", 50, 190),
    ];

    [Fact]
    public async Task The_customer_is_not_the_vendor()
    {
        var fields = await HeaderAsync(CustomerOnly, ("VendorName", "Harbour Bakery", "L4"), ("VendorAddress", "9 Quay Road, Galway, H91 AB12", "L5"),
            ("BillToName", "Harbour Bakery", "L4"), ("BillToAddress", "9 Quay Road, Galway, H91 AB12", "L5"));

        Assert.Equal(["BillToAddress", "BillToName"], fields.Keys.Order());
    }

    [Fact]
    public async Task A_name_under_the_customers_heading_is_not_the_vendor_also_when_no_customer_is_given() =>
        Assert.Empty(await HeaderAsync(CustomerOnly, ("VendorName", "Harbour Bakery", "[L4]"), ("BillToName", null, null)));

    [Fact]
    public async Task Without_a_customer_heading_one_name_is_the_vendor()
    {
        var fields = await HeaderAsync([Line("Harbour Bakery", 50, 20), Line("Receipt 12", 50, 60)], ("BillToName", "Harbour Bakery", "L1"), ("VendorName", "Harbour Bakery", "L1"));

        Assert.Equal("VendorName", Assert.Single(fields).Key);
    }

    [Fact]
    public async Task Vendor_and_customer_are_both_kept_when_each_is_in_its_own_block()
    {
        OcrTextLine[] lines = [Line("Supplier:", 50, 20), Line("Bill To:", 600, 20), Line("Alder Tools Ltd", 50, 50), Line("Harbour Bakery", 600, 50)];

        var fields = await HeaderAsync(lines, ("VendorName", "Alder Tools Ltd", "L3"), ("BillToName", "Harbour Bakery", "L4"));

        Assert.Equal(["BillToName", "VendorName"], fields.Keys.Order());
    }

    // ---- addresses ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_address_on_several_lines_is_kept_whole_with_all_its_lines()
    {
        var fields = await HeaderAsync(CustomerOnly, ("BillToAddress", "9 Quay Road, Galway, H91 AB12", "L5"));

        Assert.Equal("9 Quay Road, Galway, H91 AB12", fields["BillToAddress"].Value);
        using var place = JsonDocument.Parse(fields["BillToAddress"].LocationMetadata!);
        Assert.Equal(160, place.RootElement.GetProperty("Y").GetDecimal());
        Assert.Equal(50, place.RootElement.GetProperty("Height").GetDecimal());
    }

    [Fact]
    public async Task An_address_in_table_cells_is_read_down_its_own_column()
    {
        string[][] rows = [["Vendor", "Ship To"], ["Birch Tools Ltd", "Alder Depot"], ["9 Mill Lane", "70 North Street"], ["Leeds, LS1 4AP", "York, YO1 7HH"]];
        _tables = new NormalizedExtractionResult("x", null,
            [new NormalizedTable(1, rows.Select(r => new NormalizedTableRow(r.Select((c, i) => new NormalizedTableCell(c, i)).ToList())).ToList())], null, null);

        Assert.Equal("9 Mill Lane, Leeds, LS1 4AP", Assert.Single(await HeaderAsync([], ("VendorAddress", "9 Mill Lane, Leeds, LS1 4AP", "T1.R3.C1"))).Value.Value);
        Assert.Equal("70 North Street, York, YO1 7HH", Assert.Single(await HeaderAsync([], ("ShipToAddress", "70 North Street, York, YO1 7HH", "T1.R3.C2"))).Value.Value);
        Assert.Empty(await HeaderAsync([], ("VendorAddress", "9 Mill Lane, 70 North Street, Leeds, LS1 4AP", "T1.R3.C1")));
        Assert.Empty(await HeaderAsync([], ("BuyerAddress", "9 Mill Lane, Leeds, LS1 4AP", "T1.R3.C1")));
    }

    [Fact]
    public async Task An_ID_given_back_in_brackets_tells_the_place_but_does_not_raise_the_confidence()
    {
        OcrTextLine[] lines = [Line("Ref 88", 50, 20), Line("Job 88", 50, 50)];

        var bracketed = Assert.Single(await HeaderAsync(lines, ("Job", "88", "[L2]"))).Value;
        var bare = Assert.Single(await HeaderAsync(lines, ("Job", "88", "L2"))).Value;

        Assert.Equal((0.76m, 0.95m), (bracketed.Confidence, bare.Confidence));
        Assert.Equal(bare.LocationMetadata, bracketed.LocationMetadata);
    }

    [Theory]
    [InlineData("9 Quay Road")]        // the place is missing
    [InlineData("9 Quay Road, Galway")] // cut in the last line
    public async Task A_part_of_an_address_is_left_out(string part) =>
        Assert.Empty(await HeaderAsync(CustomerOnly, ("BillToAddress", part, "L5")));

    [Fact]
    public async Task A_part_of_the_customers_address_is_not_the_delivery_address()
    {
        var fields = await HeaderAsync(CustomerOnly, ("BillToAddress", "9 Quay Road, Galway, H91 AB12", "L5"), ("ShipToAddress", "Galway, H91 AB12", "L7"));

        Assert.Equal("BillToAddress", Assert.Single(fields).Key);
    }

    [Fact]
    public async Task An_address_cut_inside_a_line_is_left_out_and_the_whole_line_is_kept()
    {
        OcrTextLine[] lines = [Line("Ship To:", 50, 20), Line("Porto Novo, Porto, Portugal", 50, 50)];

        Assert.Empty(await HeaderAsync(lines, ("ShipToAddress", "Porto Novo, Porto", "L2")));
        Assert.Empty(await HeaderAsync(lines, ("ShipToAddress", "Novo, Porto, Portugal", "L2")));
        Assert.Equal("Porto Novo, Porto, Portugal", Assert.Single(await HeaderAsync(lines, ("ShipToAddress", "Porto Novo, Porto, Portugal", "L2"))).Value.Value);
    }

    [Fact]
    public async Task The_same_address_for_billing_and_delivery_needs_a_delivery_heading()
    {
        (string, string?, string?)[] both = [("BillToAddress", "4 Mill Lane, Leeds, LS1 4AP", "L2"), ("ShipToAddress", "4 Mill Lane, Leeds, LS1 4AP", "L2")];

        Assert.Equal("BillToAddress", Assert.Single(await HeaderAsync([Line("Bill To", 50, 20), Line("4 Mill Lane, Leeds, LS1 4AP", 50, 50)], both)).Key);
        Assert.Equal(2, (await HeaderAsync([Line("Bill To / Ship To", 50, 20), Line("4 Mill Lane, Leeds, LS1 4AP", 50, 50)], both)).Count);
    }

    // ---- payment terms ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_due_date_is_not_a_payment_term()
    {
        OcrTextLine[] lines = [Line("Payment due by 03/04/2026", 50, 20), Line("Net 45, due 03/04/2026", 50, 50), Line("Job No: AB-7781", 50, 80)];

        Assert.Empty(await HeaderAsync(lines, ("PaymentTerms", "Job No: AB-7781", "L3")));

        Assert.Empty(await HeaderAsync(lines, ("PaymentTerms", "03/04/2026", "L1")));
        Assert.Empty(await HeaderAsync(lines, ("PaymentTerms", "Payment due by 03/04/2026", "L1")));
        Assert.Equal("Net 45, due 03/04/2026", Assert.Single(await HeaderAsync(lines, ("PaymentTerms", "Net 45, due 03/04/2026", "L2"))).Value.Value);
    }

    [Fact]
    public async Task The_request_says_what_belongs_in_these_fields_and_to_leave_a_doubtful_one_empty()
    {
        await HeaderAsync(CustomerOnly, ("PaymentTerms", null, null), ("BillToAddress", null, null), ("Remark", null, null), ("TaxAmount", null, null), ("SupplierName", null, null));

        var request = Assert.Single(_client.Calls).Request;
        Assert.Contains("you are not sure", request.Instructions);
        Assert.Contains("(field PaymentTerms; text). The payment conditions", request.Input);
        Assert.Contains("every line of it", request.Input);
        Assert.Contains("without the name", request.Input);
        Assert.Contains("never shipping or a discount", request.Input);
        Assert.Contains("A purchase order is issued by the buyer", request.Input);
        Assert.Contains("(field Remark; text)\n", request.Input);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static OcrTextLine Line(string text, decimal x, decimal y)
    {
        var words = new List<OcrTextWord>();
        var left = x;
        foreach (var w in text.Split(' '))
        {
            words.Add(new OcrTextWord(w, left, y, w.Length * 10, 20));
            left += w.Length * 10 + 10;
        }

        return new OcrTextLine(1, text, x, y, left - 10 - x, 20, 1000, 1400, words);
    }

    private async Task<Dictionary<string, ExtractedField>> HeaderAsync(OcrTextLine[] lines, params (string Field, string? Value, string? Source)[] answers)
    {
        var schema = new SchemaDefinition("S", "S", answers.Select((a, i) => new FieldDefinition(a.Field, FieldDataType.String, false, null, i + 1)).ToList());
        _client.Returns(AiCompletionResult.Ok(JsonSerializer.Serialize(answers.Select((a, i) => (Key: $"f{i + 1}", a)).ToDictionary(x => x.Key, x => new { value = x.a.Value, source = x.a.Source })), 1, 1));
        var document = new DocumentContext { ExtractionResult = new ExtractionResult(Guid.NewGuid(), "s", new Dictionary<string, string>(), []) };

        await _service.RunAsync(document, schema, _tables, _ => Task.FromResult<IReadOnlyList<OcrTextLine>>(lines));

        return document.ExtractionResult!.DetailedFields.ToDictionary(f => f.Name);
    }

    private async Task<Dictionary<string, string>> RowAsync((string? Code, string? Description, string? Quantity, string? Price, string? Amount) row) => Assert.Single(await RowsAsync(row));

    private async Task<List<Dictionary<string, string>>> RowsAsync(params (string? Code, string? Description, string? Quantity, string? Price, string? Amount)[] rows)
    {
        string[] names = ["ItemCode", "Description", "Quantity", "UnitPrice", "Amount"];
        var cells = rows.Select(r => new[] { r.Code, r.Description, r.Quantity, r.Price, r.Amount }).ToList();
        var schema = new SchemaDefinition("S", "S",
        [
            new FieldDefinition("LineItems", FieldDataType.Table, false, null, 1,
                children: names.Select((n, i) => new FieldDefinition(n, i < 2 ? FieldDataType.String : FieldDataType.Number, false, null, i + 1)).ToList()),
        ]);
        var table = new NormalizedTable(1, cells.Select(r => new NormalizedTableRow(r.Select((c, i) => new NormalizedTableCell(c ?? "", i)).ToList())).ToList());
        var answer = new Dictionary<string, object>
        {
            ["t1"] = new { rows = cells.Select((r, i) => r.Select((v, c) => (v, c)).ToDictionary(x => $"c{x.c + 1}", x => new { value = x.v, source = x.v is null ? null : $"T1.R{i + 1}.C{x.c + 1}" })) },
        };
        _client.Returns(AiCompletionResult.Ok(JsonSerializer.Serialize(answer), 1, 1));
        var document = new DocumentContext { ExtractionResult = new ExtractionResult(Guid.NewGuid(), "s", new Dictionary<string, string>(), []) };

        document.ExtractionResult.DetailedFields = [.. _header];
        await _service.RunAsync(document, schema, new NormalizedExtractionResult("x", null, [table], null, null), _ => Task.FromResult<IReadOnlyList<OcrTextLine>>([]));

        return Enumerable.Range(1, rows.Length).Select(i => document.ExtractionResult!.DetailedFields.Where(f => f.Name.StartsWith($"LineItems[{i}].", StringComparison.Ordinal))
            .ToDictionary(f => f.Name[(f.Name.IndexOf('.') + 1)..], f => f.Value)).ToList();
    }
}
