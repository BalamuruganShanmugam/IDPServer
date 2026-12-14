using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// purchase_order_01.png: the item table's header came back with combined copies of its cells ("QTY UNIT", "QTY UNIT PRICE") beside "QTY",
/// "UNIT" and "PRICE", and with "TOTAL" cut to "L". Quantities and units went under the wrong headers and the Total column was dropped.
/// </summary>
public sealed class PurchaseOrderTableTests
{
    private static string Cell(int row, int col, int span, string text, decimal x, decimal y, decimal w, decimal h = 39) =>
        $"{{\"RowStart\":{row},\"ColStart\":{col},\"ColSpan\":{span},\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Rect\":[{x},{y},{w},{h}]}}";

    private static List<ExtractedField> ItemTable()
    {
        var rows = new[]
        {
            new[] { Cell(0, 0, 2, "ITEM", 47, 555, 83), Cell(0, 1, 1, "DESCRIPTION", 124, 555, 572), Cell(0, 2, 3, "QTY UNIT", 701, 556, 665),
                    Cell(0, 2, 5, "QTY UNIT PRICE", 705, 554, 848), Cell(0, 3, 1, "QTY", 718, 555, 490), Cell(0, 4, 2, "UNIT", 1206, 555, 163),
                    Cell(0, 5, 1, "PRICE", 1368, 555, 180), Cell(0, 6, 1, "L", 1548, 555, 221) },
            new[] { Cell(1, 0, 2, "1", 46, 594, 84), Cell(1, 1, 2, "Steel Bearings 50mm", 127, 594, 584), Cell(1, 3, 1, "200", 714, 593, 493),
                    Cell(1, 4, 2, "ea", 1206, 595, 163), Cell(1, 5, 1, "$12.50", 1368, 595, 179), Cell(1, 6, 1, "$2,500.00", 1546, 596, 233) },
            new[] { Cell(3, 0, 2, "3", 47, 674, 83), Cell(3, 1, 2, "Motor Couplings", 128, 673, 588), Cell(3, 3, 1, "75", 717, 672, 489),
                    Cell(3, 4, 1, "ea", 1204, 674, 159), Cell(3, 5, 1, "$34.00", 1362, 674, 186), Cell(3, 6, 1, "$2,550.00", 1547, 674, 239) },
        };
        var table = "{\"Type\":\"Table\",\"Confidence\":0.8,\"Rows\":[" + string.Join(",", rows.Select(r => "{\"Cells\":[" + string.Join(",", r) + "]}")) + "]}";
        var json = "{\"Pages\":[{\"PageNumber\":1,\"Width\":1860,\"Height\":2325,\"PageObjects\":[" + table + "]}]}";
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").Where(f => f.TableId is not null).ToList();
    }

    [Fact]
    public void Combined_Header_Cells_Do_Not_Become_Columns()
    {
        var cells = ItemTable().Select(f => $"{f.Name}={f.Value}").ToList();

        Assert.Contains("Qty=200", cells, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Qty=75", cells, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Unit=ea", cells, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, cells.Count(c => c.Equals("Unit=ea", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("Price=$34.00", cells, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(cells, c => c.StartsWith("Qty unit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_Header_Cut_To_One_Letter_Keeps_Its_Column_Until_Ocr_Completes_It()
    {
        var fields = ItemTable();
        Assert.Contains(fields, f => f.Name == "L" && f.Value == "$2,500.00");
        Assert.True(OcrLineFields.HasCutColumn(fields));

        OcrTextLine[] oneBlock =
        [
            new(1, "PO Number: PO-2024-778812", 1860, 140, 500, 30, 2480, 3100),
            new(1, "ITEM DESCRIPTION QTY UNIT PRICE TOTAL", 82, 745, 2183, 40, 2480, 3100),
        ];

        Assert.Equal(1, OcrLineFields.RepairCutColumns(fields, oneBlock));
        Assert.Equal(2, fields.Count(f => f.Name == "Total"));
        Assert.DoesNotContain(fields, f => f.Name == "L");
    }

    [Fact]
    public void A_Box_About_One_Row_Tall_Is_Not_Moved_To_An_Ocr_Line()
    {
        // PO TOTAL: label and value cells give a box 44 units tall on the band; OCR lines read off the dark band must not move it.
        var location = new LocationMetadata { PageNumber = 1, X = 1203, Y = 904, Width = 605, Height = 44, PageWidth = 1860, PageHeight = 2325 };
        var field = new ExtractedField { Name = "Po total", Value = "$9,925.00", PageNumber = 1, LocationMetadata = JsonSerializer.Serialize(location) };
        var before = field.LocationMetadata;
        OcrTextLine[] lines =
        [
            new(1, "POT", 1623, 1215, 120, 25, 2480, 3100),
            new(1, "$9,925.00", 1950, 1240, 300, 25, 2480, 3100),
        ];

        Assert.Equal(0, OcrLineLocator.Refine([field], lines));
        Assert.Equal(before, field.LocationMetadata);
    }

    [Fact]
    public void Misread_Item_Numbers_Still_Give_Item_And_Description_Columns()
    {
        // purchase_order_03.png read from OCR lines: "1" read as "fiL" and "3" as "3]".
        string Text(string text, int y) => $"{{\"Type\":\"Text\",\"Bounds\":[64,{y},1730,20],\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Confidence\":0.7}}";
        var json = "{\"Pages\":[{\"PageNumber\":1,\"Width\":1860,\"Height\":2325,\"PageObjects\":[" + string.Join(",",
            Text("ITEM DESCRIPTION QTY UNIT PRICE TOTAL", 594),
            Text("fiL Dell PowerEdge R760 Server 4 ea $4,200.00 $16,800.00", 635),
            Text("2 32GB DDR5 RAM Module 32 ea $180.00 $5,760.00", 681),
            Text("3] 2TB NVMe SSD 16 ea $240.00 $3,840.00", 719),
            Text("4 Rack Mount Kit 4 ea $95.00 $380.00", 766)) + "]}]}";
        using var doc = JsonDocument.Parse(json);
        var cells = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").Where(f => f.TableId is not null).Select(f => $"{f.Name}={f.Value}").ToList();

        Assert.Equal(["Item=1", "Item=2", "Item=3", "Item=4"], cells.Where(c => c.StartsWith("Item=", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("Description=Dell PowerEdge R760 Server", cells, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Description=2TB NVMe SSD", cells, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Qty=16", cells, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Second_Ocr_Reading_Is_Put_On_The_Scale_Of_The_First()
    {
        // The one-block reading placed every line 4.8% too far right and down.
        OcrTextLine[] normal =
        [
            new(1, "Subtotal: $26,780.00", 1602, 1053, 479, 29, 2480, 3100),
            new(1, "Tax: $1,874.60", 1600, 1103, 458, 22, 2480, 3100),
            new(1, "Shipping: $0.00", 1602, 1149, 456, 23, 2480, 3100),
            new(1, "PO Date: 12/14/2024", 1862, 200, 365, 20, 2480, 3100),
        ];
        var oneBlock = normal.Select(l => l with { X = l.X * 1.048m, Y = l.Y * 1.048m, Width = l.Width * 1.048m, Height = l.Height * 1.048m })
            .Append(new OcrTextLine(1, "PO TOTAL $28,654.60", 1701, 1288, 716, 26, 2480, 3100))
            .ToList();

        var aligned = OcrLineFields.AlignTo(oneBlock, normal);

        var tax = aligned.Single(l => l.Text.StartsWith("Tax", StringComparison.Ordinal));
        Assert.InRange(tax.Y, 1102m, 1104m);
        Assert.InRange(aligned.Single(l => l.Text.StartsWith("PO TOTAL", StringComparison.Ordinal)).Y, 1228m, 1230m);
    }

    [Fact]
    public void Readings_On_The_Same_Scale_Are_Left_As_They_Are()
    {
        OcrTextLine[] normal =
        [
            new(1, "Subtotal: $26,780.00", 1602, 1053, 479, 29, 2480, 3100),
            new(1, "Tax: $1,874.60", 1600, 1103, 458, 22, 2480, 3100),
            new(1, "Shipping: $0.00", 1602, 1149, 456, 23, 2480, 3100),
        ];

        Assert.Same(normal, OcrLineFields.AlignTo(normal, normal));
        Assert.Same(normal, OcrLineFields.AlignTo(normal, null));
    }

    [Fact]
    public void A_Line_That_Is_Not_The_Header_Changes_Nothing()
    {
        var fields = ItemTable();
        OcrTextLine[] lines = [new(1, "ITEM DESCRIPTION QTY UNIT COST TOTAL", 82, 745, 2183, 40, 2480, 3100)];

        Assert.Equal(0, OcrLineFields.RepairCutColumns(fields, lines));
        Assert.Contains(fields, f => f.Name == "L");
    }
}
