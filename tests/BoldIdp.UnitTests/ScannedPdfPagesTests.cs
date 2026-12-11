using System.Text.Json.Nodes;
using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Invoice.pdf: the invoice is a picture inside the PDF, which also holds a little real text (a notice). The extractor read the text layer
/// only, so every box on the page came back empty. Such pages are read again as images; pages whose text was read are never touched.
/// </summary>
public sealed class ScannedPdfPagesTests
{
    private static string Text(string text, double x, double y) =>
        $$"""{"Type":"Text","Bounds":[{{x}},{{y}},100,10],"Content":{"Text":"{{text}}"}}""";

    private static string Page(int number, double width, double height, params string[] objects) =>
        $$"""{"PageNumber":{{number}},"Width":{{width}},"Height":{{height}},"PageObjects":[{{string.Join(",", objects)}}]}""";

    private static string Doc(params string[] pages) => $$"""{"Pages":[{{string.Join(",", pages)}}]}""";

    private const string EmptyTable =
        """{"Type":"Table","Bounds":[35,286,540,119],"Rows":[{"Cells":[{"Rect":[36,285,100,37],"Content":{"Text":""}},{"Rect":[136,285,100,37],"Content":{"Text":"PDF"}}]}]}""";

    private static readonly string PictureInvoice = Doc(Page(1, 612, 792,
        Text("Created with a trial version of Syncfusion PDF library", 40, 12),
        Text("", 32, 124), Text("", 368, 125), Text("", 350, 209), Text("", 33, 239), EmptyTable,
        """{"Type":"Image","Bounds":[448,195,125,33],"Content":{"Text":""}}"""));

    [Fact]
    public void A_Pdf_Page_With_Mostly_Empty_Text_Boxes_Is_Read_Again()
    {
        Assert.Equal(new[] { 1 }, ScannedPdfPages.BlankTextPages(PictureInvoice));
    }

    [Fact]
    public void Pages_Whose_Text_Was_Read_Are_Left_Alone()
    {
        var normal = Doc(Page(1, 612, 792, Text("INVOICE", 40, 12), Text("Order Date: 01/02/2026", 40, 40), Text("", 40, 60), Text("Total: $10.00", 40, 80)));
        Assert.Empty(ScannedPdfPages.BlankTextPages(normal));

        // Too few boxes to judge.
        Assert.Empty(ScannedPdfPages.BlankTextPages(Doc(Page(1, 612, 792, Text("", 40, 12), Text("", 40, 40)))));
    }

    [Fact]
    public void The_Image_Read_Replaces_The_Page_With_Boxes_Scaled_To_Pdf_Units()
    {
        // The page drawn at twice the size: the image read's page is 1224 x 1584, so every box is halved.
        var imageRead = Doc(Page(1, 1224, 1584,
            Text("Order Date: 05/03/2026", 100, 400),
            """{"Type":"Table","Bounds":[70,572,1080,238],"Rows":[{"Rect":[72,570,1076,74],"Cells":[{"Rect":[72,570,200,74],"Content":{"Text":"Item"}}]}]}"""));

        var merged = ScannedPdfPages.Merge(PictureInvoice, new Dictionary<int, string> { [1] = imageRead }, out var replaced);

        Assert.Equal(1, replaced);
        var page = JsonNode.Parse(merged)!["Pages"]![0]!;
        Assert.Equal(1, page["PageNumber"]!.GetValue<int>());
        Assert.Equal(612d, page["Width"]!.GetValue<double>());
        Assert.Equal(792d, page["Height"]!.GetValue<double>());

        var text = page["PageObjects"]![0]!;
        Assert.Equal("Order Date: 05/03/2026", text["Content"]!["Text"]!.GetValue<string>());
        Assert.Equal(new[] { 50d, 200d, 50d, 5d }, text["Bounds"]!.AsArray().Select(v => v!.GetValue<double>()).ToArray());

        var cell = page["PageObjects"]![1]!["Rows"]![0]!["Cells"]![0]!;
        Assert.Equal(new[] { 36d, 285d, 100d, 37d }, cell["Rect"]!.AsArray().Select(v => v!.GetValue<double>()).ToArray());
    }

    [Fact]
    public void An_Image_Read_With_No_More_Text_Keeps_The_First_Read()
    {
        var poorRead = Doc(Page(1, 1224, 1584, Text("", 100, 400)));

        var merged = ScannedPdfPages.Merge(PictureInvoice, new Dictionary<int, string> { [1] = poorRead }, out var replaced);

        Assert.Equal(0, replaced);
        Assert.Same(PictureInvoice, merged);
    }

    [Fact]
    public void Only_The_Listed_Pages_Are_Replaced()
    {
        var twoPages = Doc(Page(1, 612, 792, Text("Page one text", 40, 12), Text("More", 40, 40), Text("Total: $1.00", 40, 60)), Page(2, 612, 792, Text("", 1, 1), Text("", 2, 2), Text("", 3, 3)));
        Assert.Equal(new[] { 2 }, ScannedPdfPages.BlankTextPages(twoPages));

        var merged = ScannedPdfPages.Merge(twoPages, new Dictionary<int, string> { [2] = Doc(Page(1, 1224, 1584, Text("Order Date: 05/03/2026", 100, 400))) }, out var replaced);

        Assert.Equal(1, replaced);
        var pages = JsonNode.Parse(merged)!["Pages"]!.AsArray();
        Assert.Equal("Page one text", pages[0]!["PageObjects"]![0]!["Content"]!["Text"]!.GetValue<string>());
        Assert.Equal(2, pages[1]!["PageNumber"]!.GetValue<int>());
        Assert.Equal("Order Date: 05/03/2026", pages[1]!["PageObjects"]![0]!["Content"]!["Text"]!.GetValue<string>());
    }

    [Fact]
    public void Only_Pdf_Content_Is_Checked()
    {
        Assert.True(ScannedPdfPages.IsPdf("%PDF-1.7\n"u8.ToArray()));
        Assert.False(ScannedPdfPages.IsPdf([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D]));
    }
}
