using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// On the scanned invoice the extractor returned the page body as one block, so every field's highlight covered most of the page. OCR lines
/// (text and position) narrow each field to the line holding its value.
/// </summary>
public sealed class OcrLineLocatorTests
{
    private static readonly string Block = Location(42.7m, 252m, 2363m, 1798m);

    private static string Location(decimal x, decimal y, decimal w, decimal h) =>
        JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = x, Y = y, Width = w, Height = h, PageWidth = 2475m, PageHeight = 2100m });

    private static readonly OcrTextLine[] Lines =
    [
        new(1, "Invoice #: INV-2024-001847", 160, 300, 420, 30, 2475, 2100),
        new(1, "Date: 12/18/2024", 160, 340, 260, 30, 2475, 2100),
        new(1, "Due Date: 01/17/2025", 160, 380, 300, 30, 2475, 2100),
        new(1, "PO Number: PO-2024-56789", 160, 420, 380, 30, 2475, 2100),
        new(1, "BILL TO:", 1300, 300, 140, 30, 2475, 2100),
        new(1, "Acme Corporation", 1300, 340, 260, 30, 2475, 2100),
        new(1, "456 Business Blvd", 1300, 380, 270, 30, 2475, 2100),
        new(1, "New York, NY 10001", 1300, 420, 290, 30, 2475, 2100),
        new(1, "Cloud Server Hosting (12 months) 12 $500.00 $6,000.00", 160, 600, 1900, 30, 2475, 2100),
        new(1, "Software License Bundle 5 $300.00 $1,500.00", 160, 650, 1900, 30, 2475, 2100),
    ];

    private static LocationMetadata Box(ExtractedField f) => JsonSerializer.Deserialize<LocationMetadata>(f.LocationMetadata!)!;

    private static ExtractedField Field(string name, string value, string? tableId = null) =>
        new() { Name = name, Value = value, LocationMetadata = Block, PageNumber = 1, TableId = tableId };

    [Fact]
    public void A_Field_In_A_Large_Block_Gets_The_Box_Of_Its_Line()
    {
        var invoice = Field("Invoice #", "INV-2024-001847");

        Assert.Equal(1, OcrLineLocator.Refine([invoice], Lines));

        var box = Box(invoice);
        Assert.Equal((160m, 300m, 420m, 30m), (box.X, box.Y, box.Width, box.Height));
        Assert.Equal(2475m, box.PageWidth);
    }

    [Fact]
    public void The_Label_Picks_The_Right_Line_When_The_Value_Is_Shared()
    {
        var lines = Lines.Append(new OcrTextLine(1, "Ship Date: 12/18/2024", 160, 900, 300, 30, 2475, 2100)).ToArray();
        var date = Field("Date", "12/18/2024");

        OcrLineLocator.Refine([date], lines);

        Assert.Equal(340m, Box(date).Y);
    }

    [Fact]
    public void A_Value_Over_Several_Lines_Gets_All_Of_Them()
    {
        var billTo = Field("Bill to", "Acme Corporation, 456 Business Blvd, New York, NY 10001");

        OcrLineLocator.Refine([billTo], Lines);

        var box = Box(billTo);
        Assert.Equal((1300m, 340m, 290m, 110m), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void Table_Cells_Get_The_Line_Of_Their_Row()
    {
        List<ExtractedField> cells =
        [
            Field("Description", "Cloud Server Hosting (12 months)", "t1"), Field("Qty", "12", "t1"), Field("Amount", "$6,000.00", "t1"),
            Field("Description", "Software License Bundle", "t1"), Field("Qty", "5", "t1"), Field("Amount", "$1,500.00", "t1"),
        ];

        OcrLineLocator.Refine(cells, Lines);

        Assert.All(cells.Take(3), c => Assert.Equal(600m, Box(c).Y));
        Assert.All(cells.Skip(3), c => Assert.Equal(650m, Box(c).Y));
    }

    [Fact]
    public void A_Value_Not_Found_Keeps_Its_Box()
    {
        var other = Field("Vendor", "Nobody Ltd");

        Assert.Equal(0, OcrLineLocator.Refine([other], Lines));
        Assert.Equal(Block, other.LocationMetadata);
    }

    [Fact]
    public void A_Field_Whose_Box_Is_Already_One_Line_Is_Left_Alone()
    {
        var phone = new ExtractedField { Name = "Phone", Value = "(415) 555-0147", LocationMetadata = Location(151.5m, 200.9m, 519.8m, 26.3m), PageNumber = 1 };
        var before = phone.LocationMetadata;

        Assert.Equal(0, OcrLineLocator.Refine([phone], Lines.Append(new OcrTextLine(1, "Phone: (415) 555-0147", 152, 201, 518, 25, 2475, 2100)).ToArray()));
        Assert.Equal(before, phone.LocationMetadata);
    }

    [Fact]
    public void No_Ocr_Lines_Changes_Nothing()
    {
        var invoice = Field("Invoice #", "INV-2024-001847");

        Assert.Equal(0, OcrLineLocator.Refine([invoice], null));
        Assert.Equal(0, OcrLineLocator.Refine([invoice], []));
        Assert.Equal(Block, invoice.LocationMetadata);
    }

    [Fact]
    public void Ocr_Pixels_Are_Scaled_To_The_Extractors_Page_Units()
    {
        // The image is 3300 x 2800 pixels; the extractor reports the page as 2475 x 2100 (points, three quarters of a pixel).
        OcrTextLine[] pixels =
        [
            new(1, "Invoice #: INV-2024-001847", 222, 375, 434, 21, 3300, 2800),
            new(1, "Date: 12/18/2024", 222, 426, 268, 23, 3300, 2800),
        ];
        var invoice = Field("Invoice #", "INV-2024-001847");

        OcrLineLocator.Refine([invoice], pixels);

        var box = Box(invoice);
        Assert.Equal((166.5m, 281.25m, 325.5m, 15.75m), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void Without_The_Image_Size_The_Box_Is_Not_Changed()
    {
        OcrTextLine[] unknownSize =
        [
            new(1, "Invoice #: INV-2024-001847", 160, 300, 420, 30),
            new(1, "Date: 12/18/2024", 160, 340, 260, 30),
        ];
        var invoice = Field("Invoice #", "INV-2024-001847");

        Assert.Equal(0, OcrLineLocator.Refine([invoice], unknownSize));
        Assert.Equal(Block, invoice.LocationMetadata);
    }
}
