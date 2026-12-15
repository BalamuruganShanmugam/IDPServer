using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// purchase_order_01.png: "PO TOTAL" is white on a dark band. The extractor cut it to "PO T" and the normal OCR read "POT", so the field never
/// matched PoTotal. The one-block OCR reading reads the band fully; a label ending in one letter is completed from it.
/// </summary>
public sealed class CutLabelRepairTests
{
    private static readonly Dictionary<int, (decimal Width, decimal Height)> Pages = new() { [1] = (1860m, 2325m) };

    private static ExtractedField Field(string name, string value, decimal x, decimal y, decimal w, decimal h, string? tableId = null) => new()
    {
        Name = name,
        Value = value,
        PageNumber = 1,
        TableId = tableId,
        LocationMetadata = JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = x, Y = y, Width = w, Height = h, PageWidth = 1860, PageHeight = 2325 }),
    };

    [Fact]
    public void A_Label_Ending_In_One_Letter_Looks_Cut()
    {
        Assert.True(OcrLineFields.LooksCut(Field("Po t", "$9,925.00", 1203, 904, 605, 44)));
        Assert.False(OcrLineFields.LooksCut(Field("Po total", "$9,925.00", 1203, 904, 605, 44)));
        Assert.False(OcrLineFields.LooksCut(Field("Tax", "$595.00", 1203, 850, 605, 30)));
        Assert.False(OcrLineFields.LooksCut(Field("Unit t", "ea", 10, 10, 10, 10, tableId: "t1")));
    }

    [Fact]
    public void A_Word_Cut_In_The_Middle_Is_Completed_From_The_One_Block_Reading()
    {
        var fields = new List<ExtractedField> { Field("Po t", "$9,925.00", 1203, 904, 605, 44) };
        // The one-block reading in image pixels (2480 x 3100): 0.75 of a pixel per page unit.
        OcrTextLine[] lines = [new(1, "PO TOTAL $9,925.00", 1610, 1212, 790, 50, 2480, 3100)];

        Assert.Equal(1, OcrLineFields.RepairCutLabels(fields, lines, Pages, allowGaps: true));
        Assert.Equal("Po total", fields[0].Name);
    }

    [Fact]
    public void Without_Gaps_Allowed_Only_A_Cut_Start_Is_Completed()
    {
        var fields = new List<ExtractedField> { Field("Po t", "$9,925.00", 1203, 904, 605, 44) };
        OcrTextLine[] lines = [new(1, "PO TOTAL $9,925.00", 1610, 1212, 790, 50, 2480, 3100)];

        Assert.Equal(0, OcrLineFields.RepairCutLabels(fields, lines, Pages));
        Assert.Equal("Po t", fields[0].Name);
    }

    [Fact]
    public void A_Different_Label_Starting_Elsewhere_Is_Not_Taken()
    {
        var fields = new List<ExtractedField> { Field("Po t", "$9,925.00", 1203, 904, 605, 44) };
        OcrTextLine[] lines = [new(1, "GRAND TOTAL $9,925.00", 1610, 1212, 790, 50, 2480, 3100)];

        Assert.Equal(0, OcrLineFields.RepairCutLabels(fields, lines, Pages, allowGaps: true));
        Assert.Equal("Po t", fields[0].Name);
    }
}
