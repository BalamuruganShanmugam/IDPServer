using BoldIdp.Application.ApiIntake;
using BoldIdp.Infrastructure.ApiIntake;
using Syncfusion.Pdf;
using Xunit;

namespace BoldIdp.UnitTests.ApiIntake;

public sealed class SyncfusionPageCounterTests
{
    private static byte[] Pdf(int pages)
    {
        using var document = new PdfDocument();
        for (var i = 0; i < pages; i++)
        {
            document.Pages.Add();
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void Counts_pdf_pages_and_treats_images_as_one_page()
    {
        var counter = new SyncfusionPageCounter();
        Assert.Equal(new PageCountResult(PageCountStatus.Ok, 3), counter.Count(InboundFileKind.Pdf, Pdf(3)));
        Assert.Equal(new PageCountResult(PageCountStatus.Ok, 1), counter.Count(InboundFileKind.Png, new byte[] { 1 }));
    }

    [Fact]
    public void Damaged_pdf_is_unreadable()
    {
        var counter = new SyncfusionPageCounter();
        Assert.Equal(PageCountStatus.Unreadable, counter.Count(InboundFileKind.Pdf, System.Text.Encoding.ASCII.GetBytes("%PDF-1.7 not really a pdf")).Status);
    }
}

