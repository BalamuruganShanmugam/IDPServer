using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>contract_02.png: OCR returned the paragraph line above "Total Contract Value: ..." and the pair itself as one line.</summary>
public sealed class OcrMergedLineHighlightTests
{
    [Fact]
    public void A_Value_Is_Highlighted_Without_Its_Label_When_Ocr_Merged_Its_Line_With_The_Line_Above()
    {
        // The line's own box covers only its first row (y 1272-1295); the label and value words sit on the row below (y 1337).
        var line = new OcrTextLine(1, "property of the Company. Total Contract Value: $155,000.00 / year", 126, 1272, 309, 23, 1860, 2475,
        [
            new OcrTextWord("property", 126, 1273, 106, 22),
            new OcrTextWord("Company.", 319, 1272, 116, 23),
            new OcrTextWord("Total", 126, 1337, 64, 18),
            new OcrTextWord("Contract", 202, 1337, 114, 18),
            new OcrTextWord("Value:", 326, 1337, 81, 18),
            new OcrTextWord("$155,000.00", 527, 1338, 186, 24),
            new OcrTextWord("/", 724, 1338, 9, 22),
            new OcrTextWord("year", 743, 1344, 65, 19),
        ]);
        var field = new ExtractedField
        {
            Name = "Total contract value",
            Value = "$155,000.00 / year",
            PageNumber = 1,
            LocationMetadata = JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = 126, Y = 1330, Width = 700, Height = 40, PageWidth = 1860, PageHeight = 2475 }),
        };

        OcrLineLocator.Refine([field], [line]);

        var box = JsonSerializer.Deserialize<LocationMetadata>(field.LocationMetadata!)!;
        // The value's words only: from "$155,000.00" to the end of "year".
        Assert.Equal(527, box.X);
        Assert.Equal(808, box.X + box.Width);
    }
}
