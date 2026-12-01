using BoldIdp.Application.Abstractions.Viewer;
using Syncfusion.Drawing;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;

namespace BoldIdp.Infrastructure;

/// <summary>
/// Converts PNG, JPEG and multi-page TIFF to PDF for the viewer. Every image frame becomes one PDF page whose size equals the
/// frame's pixel size (1 pixel = 1 point) with no margin or scaling, so OCR pixel coordinates map straight onto the page and the
/// 1-based page numbers match the source frames. No rotation or deskew is applied.
/// </summary>
public sealed class SyncfusionViewerPdfConverter : IViewerPdfConverter
{
    private readonly Dictionary<Guid, ViewerPdf?> _cache = [];
    private readonly object _gate = new();

    public ViewerPdf? TryConvert(Guid documentId, byte[] imageBytes, string? contentType)
    {
        if (imageBytes is null || imageBytes.Length == 0 || !ViewerPdfContent.RequiresConversion(contentType)) return null;

        lock (_gate)
        {
            if (_cache.TryGetValue(documentId, out var cached)) return cached;
        }

        ViewerPdf? result;
        try
        {
            result = Convert(imageBytes, contentType!);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unreadable or unsupported image: the caller falls back to serving the original file.
            result = null;
        }

        lock (_gate)
        {
            if (_cache.Count > 64) _cache.Clear();
            _cache[documentId] = result;
        }

        return result;
    }

    private static ViewerPdf Convert(byte[] bytes, string contentType)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var document = new PdfDocument();
        document.PageSettings.Margins.All = 0;
        var pages = new List<ViewerPdfPage>();

        if (contentType.Equals("image/tiff", StringComparison.OrdinalIgnoreCase))
        {
            var tiff = new PdfTiffImage(input);
            for (var frame = 0; frame < tiff.FrameCount; frame++)
            {
                tiff.ActiveFrame = frame;
                AddPage(document, tiff, pages);
            }
        }
        else
        {
            AddPage(document, new PdfBitmap(input), pages);
        }

        if (pages.Count == 0) throw new InvalidDataException("The image has no frames.");

        using var output = new MemoryStream();
        document.Save(output);
        return new ViewerPdf(output.ToArray(), pages);
    }

    private static void AddPage(PdfDocument document, PdfImage image, List<ViewerPdfPage> pages)
    {
        var width = image.Width;
        var height = image.Height;
        if (width <= 0 || height <= 0) throw new InvalidDataException("The image frame has no size.");

        var section = document.Sections.Add();
        section.PageSettings.Margins.All = 0;
        section.PageSettings.Size = new SizeF(width, height);
        var page = section.Pages.Add();
        page.Graphics.DrawImage(image, 0, 0, width, height);
        pages.Add(new ViewerPdfPage(pages.Count + 1, width, height, width, height));
    }
}
