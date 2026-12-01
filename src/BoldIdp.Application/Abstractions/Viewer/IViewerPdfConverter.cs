namespace BoldIdp.Application.Abstractions.Viewer;

/// <summary>One page of a converted viewer PDF. The PDF page is exactly the image frame size, 1 pixel = 1 point, with no margin.</summary>
public sealed record ViewerPdfPage(int PageNumber, double WidthPoints, double HeightPoints, int WidthPixels, int HeightPixels);

/// <summary>An image document converted to PDF for the viewer. <see cref="Pages"/> are 1-based and match the frame order of the source.</summary>
public sealed record ViewerPdf(byte[] PdfBytes, IReadOnlyList<ViewerPdfPage> Pages);

/// <summary>
/// Converts image documents (PNG, JPEG, multi-page TIFF) to PDF so the document viewer, which only renders PDF bytes,
/// can show them from the same file endpoint. Native PDFs are never converted. The original file is never changed.
/// </summary>
public interface IViewerPdfConverter
{
    /// <summary>Returns null when the bytes cannot be read as the given image type; callers then serve the original file.</summary>
    ViewerPdf? TryConvert(Guid documentId, byte[] imageBytes, string? contentType);
}

public static class ViewerPdfContent
{
    /// <summary>True for the image types that need a PDF for viewing. PDF and Word files are served as stored.</summary>
    public static bool RequiresConversion(string? contentType) =>
        contentType is not null
        && (contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase)
            || contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase)
            || contentType.Equals("image/tiff", StringComparison.OrdinalIgnoreCase));
}
