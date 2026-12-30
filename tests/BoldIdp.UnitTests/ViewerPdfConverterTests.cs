using BoldIdp.Application.Abstractions.Viewer;
using BoldIdp.Infrastructure;
using BoldIdp.UnitTests.TestSupport;
using Syncfusion.Pdf.Parsing;
using Syncfusion.Pdf;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ViewerPdfConverterTests
{
    private static readonly SyncfusionViewerPdfConverter Converter = new();

    private static (int Pages, float W, float H)[] PdfPages(byte[] pdf)
    {
        using var doc = new PdfLoadedDocument(pdf);
        return doc.Pages.Cast<PdfPageBase>().Select(p => (0, p.Size.Width, p.Size.Height)).ToArray();
    }

    [Fact]
    public void Png_Becomes_A_One_Page_Pdf_The_Exact_Size_Of_The_Image()
    {
        var pdf = Converter.TryConvert(Guid.NewGuid(), MockImages.Png(120, 80), "image/png");

        Assert.NotNull(pdf);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf!.PdfBytes, 0, 4));
        var page = Assert.Single(pdf.Pages);
        Assert.Equal(1, page.PageNumber);
        Assert.Equal((120, 80), (page.WidthPixels, page.HeightPixels));
        var real = Assert.Single(PdfPages(pdf.PdfBytes));
        Assert.Equal(120f, real.W, 0.5f);
        Assert.Equal(80f, real.H, 0.5f);
    }

    [Fact]
    public void Tiff_Is_Not_Converted() =>
        Assert.Null(Converter.TryConvert(Guid.NewGuid(), MockImages.Tiff((100, 60)), "image/tiff"));

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("application/msword")]
    [InlineData(null)]
    public void Pdf_And_Other_Types_Are_Not_Converted(string? contentType) =>
        Assert.Null(Converter.TryConvert(Guid.NewGuid(), MockImages.Png(10, 10), contentType));

    [Fact]
    public void Unreadable_Image_Returns_Null_So_The_Original_Is_Served() =>
        Assert.Null(Converter.TryConvert(Guid.NewGuid(), [1, 2, 3, 4, 5], "image/png"));

    [Fact]
    public void Conversion_Is_Cached_Per_Document()
    {
        var id = Guid.NewGuid();
        var first = Converter.TryConvert(id, MockImages.Png(20, 20), "image/png");
        Assert.Same(first, Converter.TryConvert(id, MockImages.Png(20, 20), "image/png"));
    }
}
