using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Xunit;
using Label = BoldIdp.Application.Extraction.SchemaFieldMatcher.Label;

namespace BoldIdp.UnitTests;

/// <summary>
/// invoice_01.png: three label/value shapes the readers did not know. A heading with its value in a one-column table below it ("BILL TO" /
/// "Acme Corporation" / ...), a label with a rate in brackets in its own box ("Tax (8%):" | "$784.00"), and a label the extractor cut short
/// ("L DUE" for "TOTAL DUE"), completed from the OCR line holding the same value.
/// </summary>
public sealed class InvoiceLayoutShapesTests
{
    private static string Cell(int row, int col, string text, decimal x, decimal y, decimal w, decimal h = 30) =>
        $"{{\"RowStart\":{row},\"ColStart\":{col},\"ColSpan\":1,\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Rect\":[{x},{y},{w},{h}]}}";

    private static string Table(params string[][] rows) =>
        "{\"Type\":\"Table\",\"Confidence\":0.6,\"Rows\":[" + string.Join(",", rows.Select(r => "{\"Cells\":[" + string.Join(",", r) + "]}")) + "]}";

    private static string Text(string text, decimal x, decimal y, decimal w, decimal h = 22) =>
        $"{{\"Type\":\"Text\",\"Bounds\":[{x},{y},{w},{h}],\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Confidence\":0.9}}";

    private static List<ExtractedField> Extract(params string[] objects)
    {
        var json = "{\"Pages\":[{\"PageNumber\":1,\"Width\":1860,\"Height\":2325,\"PageObjects\":[" + string.Join(",", objects) + "]}]}";
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").ToList();
    }

    [Fact]
    public void A_Heading_Over_A_One_Column_Table_Is_One_Field_With_The_Lines_Below_As_Its_Value()
    {
        var fields = Extract(Table(
            [Cell(0, 0, "BILL TO", 53, 180, 533), Cell(0, 1, "", 576, 178, 306)],
            [Cell(1, 0, "Acme Corporation", 55, 214, 531), Cell(1, 1, "", 570, 214, 314)],
            [Cell(2, 0, "456 Business Blvd", 55, 248, 525)],
            [Cell(3, 0, "New York, NY 10001", 54, 274, 524)],
            [Cell(4, 0, "accounts@acme.com", 56, 303, 525)]));

        var billTo = Assert.Single(fields);
        Assert.Equal("Bill to", billTo.Name);
        Assert.Equal("Acme Corporation, 456 Business Blvd, New York, NY 10001, accounts@acme.com", billTo.Value);
        Assert.Null(billTo.TableId);

        // The highlight covers the lines of the value.
        var box = JsonSerializer.Deserialize<LocationMetadata>(billTo.LocationMetadata!)!;
        Assert.Equal((54m, 214m), (box.X, box.Y));
        Assert.Equal(333m, box.Y + box.Height);
    }

    [Fact]
    public void Sentence_Fragments_In_One_Column_Are_Not_Read_As_A_Heading()
    {
        var fields = Extract(Table([Cell(0, 3, "library.", 900, 300, 100)], [Cell(1, 3, "PDF", 900, 340, 100)], [Cell(3, 2, "of Syncfusion", 700, 420, 200)]));

        Assert.DoesNotContain(fields, f => f.Name.StartsWith("Library", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_Label_Box_With_A_Rate_In_Brackets_Is_Paired_With_The_Value_Box_Beside_It()
    {
        var fields = Extract(
            Text("$9,800.00", 1472, 630, 89), Text("$784.00", 1472, 665, 72),
            Text("Subtotal:", 1202, 630, 90, 25), Text("Tax (8%):", 1200, 663, 92, 23));

        Assert.Contains(fields, f => f.Name == "Subtotal" && f.Value == "$9,800.00");
        Assert.Contains(fields, f => f.Name == "Tax (8%)" && f.Value == "$784.00");
    }

    [Fact]
    public void A_Box_With_Digits_Outside_Brackets_Is_Still_Not_A_Label()
    {
        var fields = Extract(Text("Room 12", 100, 300, 90), Text("Booked", 300, 300, 80));

        Assert.DoesNotContain(fields, f => f.Value == "Booked");
    }

    [Fact]
    public void A_Rate_Or_Unit_In_Brackets_Does_Not_Stop_A_Schema_Match()
    {
        static FieldDefinition Leaf(string name, int order) => new(name, FieldDataType.String, false, null, order, null);
        var schema = new SchemaDefinition("Invoice", "Invoice", [Leaf("Tax", 1), Leaf("Weight", 2), Leaf("TaxRate", 3)]);

        var paths = SchemaFieldMatcher.Match([new Label("Tax (8%)", null), new Label("Weight (kg)", null), new Label("Tax Rate", null)], schema).Paths;

        Assert.Equal(["Tax", "Weight", "TaxRate"], paths);
    }

    [Fact]
    public void A_Label_The_Extractor_Cut_Short_Is_Completed_From_The_Ocr_Line_With_The_Same_Value()
    {
        var fields = new List<ExtractedField>
        {
            Field("L due", "$10,584.00", 1450, 723, 359, 35),
            Field("Subtotal", "$9,800.00", 1472, 630, 89, 22),
        };
        OcrTextLine[] lines =
        [
            new(1, "Subtotal: $9,800.00", 1200, 628, 362, 28, 1860, 2325),
            new(1, "TOTAL DUE $10,584.00", 1210, 722, 590, 36, 1860, 2325),
        ];

        Assert.Equal(1, OcrLineFields.RepairCutLabels(fields, lines, Pages));
        Assert.Equal(["Total due", "Subtotal"], fields.Select(f => f.Name));
    }

    [Fact]
    public void A_Pair_Beside_Another_Pair_On_The_Ocr_Line_Keeps_Its_Own_Label()
    {
        // contract_01.png: "Agreement Type: Fixed-Term Services" and "Term: 24 Months" share one OCR line. The text before "24 Months" holds the
        // first pair too, so it is not "Term" cut short.
        var fields = new List<ExtractedField> { Field("Term", "24 Months", 1450, 723, 359, 35) };
        OcrTextLine[] lines = [new(1, "Agreement Type: Fixed-Term Services Term: 24 Months", 1200, 722, 900, 36, 1860, 2325)];

        Assert.Equal(0, OcrLineFields.RepairCutLabels(fields, lines, Pages));
        Assert.Equal("Term", fields[0].Name);
    }

    [Fact]
    public void A_Different_Label_On_The_Ocr_Line_Does_Not_Rename_The_Field()
    {
        var fields = new List<ExtractedField> { Field("Balance", "$10,584.00", 1450, 723, 359, 35) };
        OcrTextLine[] lines = [new(1, "TOTAL DUE $10,584.00", 1210, 722, 590, 36, 1860, 2325)];

        Assert.Equal(0, OcrLineFields.RepairCutLabels(fields, lines, Pages));
        Assert.Equal("Balance", fields[0].Name);
    }

    private static readonly Dictionary<int, (decimal Width, decimal Height)> Pages = new() { [1] = (1860m, 2325m) };

    private static ExtractedField Field(string name, string value, decimal x, decimal y, decimal w, decimal h) => new()
    {
        Name = name,
        Value = value,
        PageNumber = 1,
        LocationMetadata = JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = x, Y = y, Width = w, Height = h, PageWidth = 1860, PageHeight = 2325 }),
    };
}
