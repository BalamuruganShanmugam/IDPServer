using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// insurance_claim_02.png: the data extractor returned nothing for the totals under the claim table, while OCR read them. Lines no extracted
/// field covers are read as fields; the extractor's own fields always win.
/// </summary>
public sealed class OcrLineFieldsTests
{
    private static readonly Dictionary<int, (decimal Width, decimal Height)> Page = new() { [1] = (1860m, 2475m) };

    // OCR boxes in image pixels; the image here is the page size, so no scaling.
    private static OcrTextLine Line(string text, decimal x, decimal y, decimal w, decimal h = 30) => new(1, text, x, y, w, h, 1860, 2475);

    private static ExtractedField TableCell(string value, decimal x, decimal y, decimal w) => new()
    {
        Name = "Claimed",
        Value = value,
        PageNumber = 1,
        TableId = "t1",
        LocationMetadata = JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = x, Y = y, Width = w, Height = 34, PageWidth = 1860, PageHeight = 2475 }),
    };

    [Fact]
    public void Totals_The_Extractor_Skipped_Are_Read_From_Ocr()
    {
        var fields = new List<ExtractedField> { TableCell("$1,200.00", 771, 986, 675) };
        OcrTextLine[] lines =
        [
            Line("Content Cleaning $1,200.00 $1,100.00", 47, 986, 1700),
            Line("Total Claimed: $12,450.00", 660, 1040, 400),
            Line("Deductible: $1,000.00", 660, 1080, 330),
            Line("NET PAYABLE $10,950.00", 800, 1130, 420),
        ];

        Assert.Equal(3, OcrLineFields.AddMissing(fields, lines, Page, "ocr"));

        var added = fields.Skip(1).Select(f => $"{f.Name}={f.Value}").ToArray();
        Assert.Equal(new[] { "Total claimed=$12,450.00", "Deductible=$1,000.00", "Net payable=$10,950.00" }, added);
        Assert.All(fields.Skip(1), f => Assert.Equal(OcrLineFields.OcrConfidence, f.Confidence));
    }

    [Fact]
    public void A_Label_And_Its_Value_Read_As_Two_Ocr_Lines_Are_Joined()
    {
        var fields = new List<ExtractedField>();
        OcrTextLine[] lines = [Line("Total Claimed:", 660, 1040, 150), Line("$12,450.00", 830, 1038, 160)];

        OcrLineFields.AddMissing(fields, lines, Page, "ocr");

        var field = Assert.Single(fields);
        Assert.Equal(("Total claimed", "$12,450.00"), (field.Name, field.Value));
    }

    [Fact]
    public void A_Label_The_Extractor_Already_Found_Is_Not_Added_Again()
    {
        var fields = new List<ExtractedField> { new() { Name = "Phone", Value = "(402) 555-0176", PageNumber = 1 } };

        Assert.Equal(0, OcrLineFields.AddMissing(fields, [Line("Phone: 1-800-555-0144", 60, 1240, 300)], Page, "ocr"));
        Assert.Single(fields);
    }

    [Fact]
    public void Lines_Inside_Extracted_Boxes_And_Lines_Without_Values_Add_Nothing()
    {
        var fields = new List<ExtractedField> { TableCell("$950.00", 760, 950, 683) };
        OcrTextLine[] lines =
        [
            Line("Plumbing Repair: $950.00", 770, 950, 600),
            Line("SECTION D - ADJUSTER", 57, 1200, 254),
            Line("78 Willow Bend, Omaha, NE 68114", 180, 351, 563),
        ];

        Assert.Equal(0, OcrLineFields.AddMissing(fields, lines, Page, "ocr"));
    }

    [Fact]
    public void Without_Ocr_Lines_Or_Page_Sizes_Nothing_Is_Added()
    {
        var fields = new List<ExtractedField>();
        Assert.Equal(0, OcrLineFields.AddMissing(fields, null, Page, "ocr"));
        Assert.Equal(0, OcrLineFields.AddMissing(fields, [Line("Deductible: $1,000.00", 660, 1080, 330)], new Dictionary<int, (decimal, decimal)>(), "ocr"));
        Assert.Empty(fields);
    }
}
