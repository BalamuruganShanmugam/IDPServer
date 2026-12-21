using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Issues from the Selection issues review (lease agreements, medical insurance form, purchase orders): highlights cover a field's label and
/// value together; rows the extractor returned twice (whole and in pieces) keep their full labels; a label cell holding spill-over lines is
/// still a label; item rows with a unit column and an item number read into their own columns; a page returned as one page-sized table is
/// read from OCR lines.
/// </summary>
public sealed class SelectionIssuesTests
{
    private static string Cell(int row, int col, int span, string text, decimal x, decimal y, decimal w, decimal h = 37) =>
        $"{{\"RowStart\":{row},\"ColStart\":{col},\"ColSpan\":{span},\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Rect\":[{x},{y},{w},{h}]}}";

    private static string Table(params string[][] rows) =>
        "{\"Type\":\"Table\",\"Confidence\":0.8,\"Rows\":[" + string.Join(",", rows.Select(r => "{\"Cells\":[" + string.Join(",", r) + "]}")) + "]}";

    private static string Text(string text, decimal x, decimal y, decimal w, decimal h = 24) =>
        $"{{\"Type\":\"Text\",\"Bounds\":[{x},{y},{w},{h}],\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Confidence\":0.9}}";

    private static List<ExtractedField> Extract(params string[] objects)
    {
        var json = "{\"Pages\":[{\"PageNumber\":1,\"Width\":1860,\"Height\":2475,\"PageObjects\":[" + string.Join(",", objects) + "]}]}";
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").ToList();
    }

    private static LocationMetadata Box(ExtractedField f) => JsonSerializer.Deserialize<LocationMetadata>(f.LocationMetadata!)!;

    [Fact]
    public void A_Row_Returned_Whole_And_In_Pieces_Keeps_Its_Full_Labels_And_Values()
    {
        // lease_agreement_02.png: "Lease No:" beside "No: CLSE-2024-5540"; "Date:" inside "Date: 11/18/2024"; "Term:" then "60 Months".
        var fields = Extract(Table(
            [Cell(0, 0, 2, "Lease No:", 49, 151, 139), Cell(0, 1, 2, "No: CLSE-2024-5540", 133, 150, 527), Cell(0, 2, 3, "Date: 11/18/2024", 653, 149, 931),
             Cell(0, 2, 1, "Date:", 656, 150, 418), Cell(0, 3, 1, "11/18/2024", 1070, 150, 208), Cell(0, 3, 2, "11/18/2024", 1074, 149, 472)],
            [Cell(1, 0, 2, "Lease Type: Commercial (NNN)", 48, 188, 607), Cell(1, 0, 2, "Lease Type:", 51, 188, 135), Cell(1, 2, 1, "Term:", 654, 188, 419),
             Cell(1, 3, 1, "60 Months", 1071, 188, 226), Cell(1, 3, 1, "60 Months", 1075, 188, 464)]));

        var pairs = fields.Select(f => $"{f.Name}={f.Value}").ToList();
        Assert.Contains(pairs, p => p.StartsWith("Lease no=CLSE-2024-5540", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(pairs, p => p.StartsWith("Term=60 Months", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(fields, f => f.Value.EndsWith(':'));
        Assert.DoesNotContain(fields, f => f.Name.Equals("No", StringComparison.OrdinalIgnoreCase));

        // The highlight of Lease No covers its label and its value.
        var leaseNo = fields.First(f => f.Name.Equals("Lease no", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(49m, Box(leaseNo).X);
        Assert.Equal(660m, Box(leaseNo).X + Box(leaseNo).Width);
    }

    [Fact]
    public void A_Label_Cell_With_Spill_Over_Lines_Is_Still_A_Label()
    {
        // medical_insurance_filled.png: "Insurance Provider:" came back with "No.:" (from "Policy No.:" below) in the same cell.
        var fields = Extract(Table(
            [Cell(12, 1, 4, "Insurance Provider:\r\nNo.:", 109, 777, 839, 76), Cell(12, 8, 3, "United Healthcare", 1482, 776, 602, 52), Cell(12, 11, 1, "Phone:", 2082, 777, 279, 53)]));

        Assert.Contains(fields, f => f.Name.Equals("Insurance provider", StringComparison.OrdinalIgnoreCase) && f.Value == "United Healthcare");
    }

    [Fact]
    public void A_Label_Cell_And_Its_Value_Cell_Share_One_Highlight()
    {
        // lease_agreement_01.png: "Pet Deposit:" | "$300.00".
        var fields = Extract(Table(
            [Cell(3, 0, 1, "Pet Deposit:", 95, 805, 204, 32), Cell(3, 1, 1, "$300.00", 300, 805, 402, 31), Cell(3, 2, 1, "Payment Method:", 702, 805, 467, 32), Cell(3, 3, 1, "ACH / Online Portal", 1169, 805, 157, 32)]));

        var pet = fields.Single(f => f.Name.Equals("Pet deposit", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((95m, 805m, 607m, 32m), (Box(pet).X, Box(pet).Y, Box(pet).Width, Box(pet).Height));
    }

    [Fact]
    public void A_Label_Box_And_Its_Value_Box_Share_One_Highlight()
    {
        var fields = Extract(Text("Subtotal:", 1202, 630, 90, 25), Text("$9,800.00", 1472, 630, 89, 22));

        var subtotal = fields.Single(f => f.Name == "Subtotal");
        Assert.Equal((1202m, 630m, 359m, 25m), (Box(subtotal).X, Box(subtotal).Y, Box(subtotal).Width, Box(subtotal).Height));
    }

    [Fact]
    public void Item_Rows_With_A_Unit_And_An_Item_Number_Fill_Every_Column()
    {
        // purchase_order_03.png read as lines.
        var fields = Extract(
            Text("ITEM DESCRIPTION QTY UNIT PRICE TOTAL", 61, 566, 1637),
            Text("1 Dell PowerEdge R760 Server 4 ea $4,200.00 $16,800.00", 61, 609, 1659),
            Text("2 32GB DDR5 RAM Module 32 ea $180.00 $5,760.00", 61, 650, 1650));

        var rows = fields.Where(f => f.TableId is not null).Select(f => $"{f.Name}={f.Value}").ToList();
        Assert.Contains("Description=Dell PowerEdge R760 Server", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Qty=4", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Unit=ea", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Price=$4,200.00", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Total=$5,760.00", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Item=2", rows, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Item_Rows_Without_A_Unit_Read_As_Before()
    {
        var fields = Extract(
            Text("Description Qty Unit Price Amount", 60, 500, 1600),
            Text("Cloud Server Hosting (12 months) 12 $500.00 $6,000.00", 60, 540, 1600));

        var rows = fields.Where(f => f.TableId is not null).Select(f => $"{f.Name}={f.Value}").ToList();
        Assert.Contains("Description=Cloud Server Hosting (12 months)", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Unit price=$500.00", rows, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Amount=$6,000.00", rows, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_Ocr_Label_Line_Beside_The_Value_Line_Is_Not_In_The_Highlight()
    {
        var block = JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = 0, Y = 0, Width = 1860, Height = 2325, PageWidth = 1860, PageHeight = 2325 });
        var field = new ExtractedField { Name = "Pet deposit", Value = "$300.00", PageNumber = 1, LocationMetadata = block };
        OcrTextLine[] lines =
        [
            new(1, "Pet Deposit:", 95, 805, 204, 30, 1860, 2325),
            new(1, "$300.00", 300, 806, 110, 28, 1860, 2325),
            new(1, "Late Fee: $75 after 5th", 702, 770, 400, 30, 1860, 2325),
        ];

        OcrLineLocator.Refine([field], lines);

        Assert.Equal((300m, 806m, 110m, 28m), (Box(field).X, Box(field).Y, Box(field).Width, Box(field).Height));
    }

    [Fact]
    public void A_Page_Returned_As_One_Page_Sized_Table_Is_Read_From_Ocr_Lines()
    {
        const string raw = "{\"Pages\":[{\"PageNumber\":1,\"Width\":1860,\"Height\":2325,\"PageObjects\":[" +
            "{\"Type\":\"Paragraph title\",\"Bounds\":[1378,53,264,23],\"Content\":{\"Text\":\"PURCHASE ORDER\"}}," +
            "{\"Type\":\"Table\",\"Bounds\":[0,76,1859,2223],\"Rows\":[]}]}]}";
        Assert.Equal([1], OcrGridPages.PageSizedTablePages(raw));

        OcrTextLine[] lines =
        [
            new(1, "Tax: $1,874.60", 1600, 1103, 481, 36, 2480, 3100),
            new(1, "PO TOTAL $28,654.60", 1623, 1229, 683, 40, 2480, 3100),
        ];
        var replaced = OcrGridPages.Replace(raw, [1], lines, out var count);
        Assert.Equal(1, count);

        using var doc = JsonDocument.Parse(replaced);
        var fields = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").ToList();
        Assert.Contains(fields, f => f.Name == "Tax" && f.Value == "$1,874.60");
        Assert.Contains(fields, f => f.Name.Equals("Po total", StringComparison.OrdinalIgnoreCase) && f.Value == "$28,654.60");

        // Boxes are in the page's units: 1600 px of 2480 is 1200 of 1860.
        var tax = fields.Single(f => f.Name == "Tax");
        Assert.Equal(1200m, Box(tax).X);
    }

    [Fact]
    public void Ordinary_Tables_Are_Not_Page_Sized()
    {
        const string raw = "{\"Pages\":[{\"PageNumber\":1,\"Width\":2475,\"Height\":3150,\"PageObjects\":[{\"Type\":\"Table\",\"Bounds\":[98,163,2273,2277],\"Rows\":[]}]}]}";

        Assert.Empty(OcrGridPages.PageSizedTablePages(raw));
        Assert.Same(raw, OcrGridPages.Replace(raw, [], [new(1, "Tax: $1.00", 1, 1, 10, 10, 2480, 3100)], out _));
    }
}
