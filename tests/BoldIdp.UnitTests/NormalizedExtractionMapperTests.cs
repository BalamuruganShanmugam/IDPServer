using System.Text;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class NormalizedExtractionMapperTests
{
    private const string Provider = BoldIdp.SharedKernel.ExtractionEngineNames.SyncfusionSmartDataExtraction;

    // Builds a layout payload in the shape the adapter already understands: Pages -> PageObjects (Text / Table).
    private static string Layout(string[] lines, string[][]? table = null, string? entities = null)
    {
        var objs = new List<string>
        {
            "{\"Type\":\"Text\",\"Content\":{\"Text\":" + System.Text.Json.JsonSerializer.Serialize(string.Join("\n", lines)) + "},\"Bounds\":[10,20,300,40]}"
        };
        if (table is not null)
        {
            var rows = string.Join(",", table.Select(r => "{\"Cells\":[" + string.Join(",", r.Select(c =>
                "{\"Content\":[{\"Type\":\"Text\",\"Content\":{\"Text\":" + System.Text.Json.JsonSerializer.Serialize(c) + "}}]}")) + "]}"));
            objs.Add("{\"Type\":\"Table\",\"Rows\":[" + rows + "]}");
        }
        return "{\"Pages\":[{\"PageNumber\":1,\"PageObjects\":[" + string.Join(",", objs) + "]}]"
            + (entities is null ? "" : ",\"Entities\":" + entities) + "}";
    }

    private static IReadOnlyCollection<ExtractedField> FieldsOf(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, Provider);
    }

    private static NormalizedExtractionResult Map(string json) =>
        SyncfusionNormalizedExtractionMapper.Map(json, FieldsOf(json), Provider, "DataExtractor");

    public static TheoryData<string, string[], string[][]> Samples => new()
    {
        { "Invoice", ["Invoice Number: INV-1001", "Vendor Name: Acme Ltd", "Total Amount: 1250.00"], [["Item", "Qty", "Amount"], ["Widget", "5", "1250.00"]] },
        { "Purchase Order", ["PO Number: PO-77", "Supplier Name: Globex", "Total Amount: 900.00"], [["Item", "Qty"], ["Bolt", "100"]] },
        { "Bank Statement", ["Account Number: 123456", "Closing Balance: 4200.10"], [["Date", "Amount"], ["2025-01-02", "-10.00"], ["2025-01-03", "55.00"]] },
        { "Receipt", ["Merchant Name: Corner Shop", "Total Amount: 12.50"], [["Item", "Price"], ["Milk", "2.50"]] },
        { "Tax Document", ["Taxpayer Name: Jane Roe", "Tax Year: 2024"], [["Line", "Amount"], ["1", "5000"]] },
        { "ID Card", ["Full Name: John Doe", "Document Number: ID99887"], [["Field", "Value"], ["Nationality", "XY"]] },
        { "Passport", ["Passport Number: P1234567", "Full Name: John Doe", "Nationality: XY"], [["Field", "Value"], ["Country Code", "XYZ"]] }
    };

    [Theory, MemberData(nameof(Samples))]
    public void Text_Fields_And_Tables_Are_Mapped_Losslessly(string type, string[] lines, string[][] table)
    {
        _ = type;
        var json = Layout(lines, table);
        var legacy = FieldsOf(json);
        var result = SyncfusionNormalizedExtractionMapper.Map(json, legacy, Provider, "DataExtractor");

        foreach (var line in lines) Assert.Contains(line, result.Text);

        Assert.Equal(legacy.Count, result.Fields.Count);
        Assert.True(legacy.Count > 0);
        foreach (var f in legacy)
        {
            var n = Assert.Single(result.Fields, x => x.Name == f.Name && x.Value == f.Value);
            Assert.Equal(f.Confidence, n.Confidence);
            Assert.Equal(f.PageNumber, n.PageNumber);
            Assert.Equal(f.Source, n.ProviderMetadata["source"]);
            if (f.LocationMetadata is not null) Assert.Equal(f.LocationMetadata, n.ProviderMetadata["locationMetadata"]);
        }

        var t = Assert.Single(result.Tables);
        Assert.Equal(1, t.PageNumber);
        Assert.Equal(table.Length, t.Rows.Count);
        for (var r = 0; r < table.Length; r++)
        {
            Assert.Equal(table[r], t.Rows[r].Cells.Select(c => c.Text));
            Assert.Equal(Enumerable.Range(0, table[r].Length), t.Rows[r].Cells.Select(c => c.ColumnIndex));
        }
        Assert.Equal(table.Max(r => r.Length), t.ColumnCount);
    }

    [Fact]
    public void Metadata_Carries_Provider_Model_And_Page_Count()
    {
        var m = Map(Layout(["Invoice Number: INV-1"])).Metadata;
        Assert.Equal(Provider, m.ProviderName);
        Assert.Equal("DataExtractor", m.ModelName);
        Assert.Equal(1, m.PageCount);
    }

    [Fact]
    public void Entities_Are_Mapped_When_The_Provider_Emits_Them_And_Are_Never_Invented()
    {
        var withEntities = Map(Layout(["Invoice Number: INV-1"],
            entities: "[{\"Type\":\"Organization\",\"Value\":\"Acme Ltd\",\"Confidence\":0.9},{\"Type\":\"Date\",\"Value\":\"2025-01-01\"}]"));
        Assert.Equal(2, withEntities.Entities.Count);
        Assert.Equal("Organization", withEntities.Entities[0].Type);
        Assert.Equal("Acme Ltd", withEntities.Entities[0].Value);
        Assert.Equal(0.9m, withEntities.Entities[0].Confidence);
        Assert.Equal("Date", withEntities.Entities[1].Type);

        Assert.Empty(Map(Layout(["Invoice Number: INV-1"])).Entities);
    }

    [Fact]
    public void Multiple_Pages_Keep_Page_Numbers_And_Order()
    {
        var json = "{\"Pages\":[{\"PageNumber\":1,\"PageObjects\":[{\"Type\":\"Text\",\"Content\":{\"Text\":\"Invoice Number: A\"}}]},"
                 + "{\"PageNumber\":2,\"PageObjects\":[{\"Type\":\"Text\",\"Content\":{\"Text\":\"Total Amount: 5\"}},"
                 + "{\"Type\":\"Table\",\"Rows\":[{\"Cells\":[{\"Content\":[{\"Type\":\"Text\",\"Content\":{\"Text\":\"x\"}}]}]}]}]}]}";
        var r = Map(json);
        Assert.Equal(2, r.Metadata.PageCount);
        Assert.True(r.Text.IndexOf("Invoice Number: A", StringComparison.Ordinal) < r.Text.IndexOf("Total Amount: 5", StringComparison.Ordinal));
        Assert.Equal(2, Assert.Single(r.Tables).PageNumber);
    }

    private const string PassportJson = "{\"Pages\":[{\"PageNumber\":1,\"Width\":2100.0,\"Height\":2550.0,\"PageObjects\":["
        + "{\"Type\":\"Header\",\"Bounds\":[1,2,3,4],\"Content\":{\"Text\":\"Letterhead\",\"Style\":{\"FontName\":\"Helvetica\",\"FontStyle\":1,\"FontSize\":14.0}},\"Confidence\":0.7},"
        + "{\"Type\":\"Chart\",\"Bounds\":[5,6,7,8],\"Content\":{\"Text\":\"Passport Number:\\r\\nC45678901\",\"words\":[]},\"Data\":\"iVBOR\",\"Confidence\":0.3},"
        + "{\"Type\":\"Barcode\",\"BarcodeType\":\"QR_CODE\",\"Content\":\"QR-1\",\"Bounds\":[1,1,1,1],\"Confidence\":0.9}],"
        + "\"FormObjects\":[{\"X\":1,\"Y\":2,\"Width\":3,\"Height\":4,\"Type\":3,\"Confidence\":0.8}],"
        + "\"BarcodeObjects\":[{\"Type\":\"Barcode\",\"BarcodeType\":\"CODE_128\",\"Content\":\"B-2\"}]}]}";

    [Fact]
    public void Additional_Page_Objects_Forms_And_Barcodes_Are_Preserved()
    {
        var r = SyncfusionNormalizedExtractionMapper.Map(PassportJson, [], Provider, "DataExtractor");

        Assert.Contains("C45678901", r.Text);
        Assert.DoesNotContain("Letterhead", r.Text);
        Assert.DoesNotContain("iVBOR", r.Text);
        Assert.Contains(r.Objects, o => o.Type == "Header" && o.Text == "Letterhead" && o.FontStyle == 1 && o.Confidence == 0.7m);
        Assert.Contains(r.Objects, o => o.Type == "Chart" && o.Bounds.Count == 4);
        Assert.Equal(2, r.Barcodes.Count);
        Assert.Contains(r.Barcodes, b => b.BarcodeType == "QR_CODE" && b.Value == "QR-1");
        var form = Assert.Single(r.FormFields);
        Assert.Equal("Signature", form.Kind);
        Assert.Equal(4, form.Bounds.Count);
        var page = Assert.Single(r.Pages);
        Assert.Equal(2100.0, page.Width);
    }

    [Fact]
    public void Table_Cells_Keep_Spans_Positions_And_Value_Text()
    {
        var json = "{\"Pages\":[{\"PageNumber\":1,\"PageObjects\":[{\"Type\":\"Table\",\"Rows\":[{\"Cells\":["
            + "{\"Type\":\"td\",\"Rect\":[1,2,3,4],\"RowSpan\":2,\"ColSpan\":3,\"RowStart\":0,\"ColStart\":1,\"Content\":{\"Value\":\"Total\"}},"
            + "{\"Content\":{\"Text\":\"plain\"}}]}]}]}]}";
        var cells = Assert.Single(Map(json).Tables).Rows[0].Cells;
        Assert.Equal("Total", cells[0].Text);
        Assert.Equal(2, cells[0].RowSpan);
        Assert.Equal(3, cells[0].ColSpan);
        Assert.Equal(0, cells[0].RowStart);
        Assert.Equal(1, cells[0].ColStart);
        Assert.Equal(new[] { 1d, 2d, 3d, 4d }, cells[0].Bounds);
        Assert.Equal("plain", cells[1].Text);
        Assert.Equal(1, cells[1].RowSpan);
        Assert.Null(cells[1].RowStart);
    }

    public static TheoryData<string?> EmptyOrMalformed => new()
    {
        { null }, { "" }, { "   " }, { "not json at all" }, { "{\"Pages\":" }, { "[1,2,3" }
    };

    [Theory, MemberData(nameof(EmptyOrMalformed))]
    public void Null_Empty_Or_Malformed_Input_Yields_The_Empty_Model_Without_Throwing(string? json)
    {
        var fields = new[] { new ExtractedField { Name = "A", Value = "B", Confidence = 1m, Source = Provider } };
        var r = SyncfusionNormalizedExtractionMapper.Map(json, fields, Provider, "DataExtractor");
        AssertEmpty(r);
    }

    [Fact]
    public void Null_Fields_Are_Treated_As_No_Fields()
    {
        var r = SyncfusionNormalizedExtractionMapper.Map(Layout(["Invoice Number: A"]), null, Provider, null);
        Assert.Empty(r.Fields);
        Assert.Contains("Invoice Number: A", r.Text);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Pages\":[]}")]
    [InlineData("{\"Pages\":[{}]}")]
    [InlineData("{\"Pages\":[{\"PageObjects\":[]}]}")]
    [InlineData("{\"Pages\":[{\"PageObjects\":[{\"Type\":\"Table\"}]}]}")]
    [InlineData("{\"Pages\":[{\"PageObjects\":[{\"Type\":\"Table\",\"Rows\":[{}]}]}]}")]
    [InlineData("{\"Pages\":[{\"PageObjects\":[{\"Type\":\"Text\"}]}]}")]
    [InlineData("{\"Pages\":\"oops\"}")]
    public void Missing_Or_Partial_Sections_Map_To_Empty_Collections(string json)
    {
        var r = SyncfusionNormalizedExtractionMapper.Map(json, null, Provider, null);
        Assert.Empty(r.Tables);
        Assert.Empty(r.Entities);
        Assert.Empty(r.Fields);
        Assert.Equal(string.Empty, r.Text);
    }

    [Fact]
    public void Unknown_Sections_Are_Ignored()
    {
        var r = SyncfusionNormalizedExtractionMapper.Map("{\"Pages\":[{\"PageObjects\":[{\"Type\":\"Image\"},{\"Type\":\"Text\",\"Content\":{\"Text\":\"hello\"}}]}],\"Extra\":{\"x\":1}}", null, Provider, null);
        Assert.Equal("hello", r.Text);
    }

    [Fact]
    public void FromText_Maps_Fallback_Text_And_Fields()
    {
        var fields = new[] { new ExtractedField { Name = "FileName", Value = "a.pdf", Confidence = 1m, Source = "FallbackMetadata" } };
        var r = SyncfusionNormalizedExtractionMapper.FromText("some ocr text", fields, Provider, "OCR");
        Assert.Equal("some ocr text", r.Text);
        Assert.Single(r.Fields);
        Assert.Empty(r.Tables);
        Assert.Equal("OCR", r.Metadata.ModelName);
        var none = SyncfusionNormalizedExtractionMapper.FromText(null, null, Provider, null);
        Assert.Equal(string.Empty, none.Text);
        Assert.Empty(none.Fields);
        Assert.Empty(none.Tables);
        Assert.Empty(none.Entities);
    }

    [Fact]
    public void Model_Collections_Are_Defensive_Copies_And_Never_Null()
    {
        var src = new List<NormalizedField> { new("A", "B", 1m) };
        var r = new NormalizedExtractionResult("t", src, null, null, null);
        src.Clear();
        Assert.Single(r.Fields);
        Assert.NotNull(r.Tables); Assert.NotNull(r.Entities); Assert.NotNull(r.Metadata);
        AssertEmpty(NormalizedExtractionResult.Empty);
        AssertEmpty(new NormalizedExtractionResult(null, null, null, null, null));
    }

    // ---- Provider integration (existing IExtractionProvider seam) ----

    private sealed class FakeOcr(string? text) : BoldIdp.Domain.IOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OcrResult { RawText = text ?? string.Empty });
    }

    [Fact]
    public async Task Existing_Provider_Populates_Normalized_On_The_Fallback_Path_And_Keeps_Legacy_Fields()
    {
        var provider = new SyncfusionDocumentExtractionProvider(new FakeOcr("Invoice Number: INV-9\nTotal: 84"), new SyncfusionLayoutFieldExtractor());
        var doc = new DocumentContext { Id = Guid.NewGuid(), FileName = "x.pdf", ContentType = "application/pdf", ContentBytes = Encoding.UTF8.GetBytes("not a pdf") };

        var result = await provider.ProcessAsync(doc);

        Assert.NotEmpty(result.DetailedFields);
        Assert.Equal(result.DetailedFields.Count, result.Normalized.Fields.Count);
        Assert.Contains("INV-9", result.Normalized.Text);
        Assert.Equal(BoldIdp.SharedKernel.ExtractionEngineNames.SyncfusionSmartDataExtraction, result.Normalized.Metadata.ProviderName);
    }

    [Fact]
    public void Legacy_ExtractionResult_Defaults_To_The_Empty_Normalized_Model()
    {
        AssertEmpty(new ExtractionResult().Normalized);
        AssertEmpty(new ExtractionResult(Guid.NewGuid(), "p", new Dictionary<string, string>()).Normalized);
    }

    private static void AssertEmpty(NormalizedExtractionResult r)
    {
        Assert.Equal(string.Empty, r.Text);
        Assert.Empty(r.Fields);
        Assert.Empty(r.Tables);
        Assert.Empty(r.Entities);
        Assert.Equal(string.Empty, r.Metadata.ProviderName);
        Assert.Equal(0, r.Metadata.PageCount);
        Assert.Empty(r.Metadata.Properties);
    }
}
