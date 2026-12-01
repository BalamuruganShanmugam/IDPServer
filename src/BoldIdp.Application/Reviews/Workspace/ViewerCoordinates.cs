using BoldIdp.Application.Abstractions.Viewer;
using BoldIdp.Contracts.Documents;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// Chooses the coordinate unit the viewer receives for a document and converts field locations to it.
/// Native PDFs keep points. Images are shown as converted PDFs, so their OCR pixel coordinates are returned as 0-1 fractions of the
/// page, which stay correct however the image is scaled into the PDF.
/// </summary>
public static class ViewerCoordinates
{
    public const string Points = "points";
    public const string Normalized = "normalized";

    /// <summary>"normalized" when the document is an image and every located field carries the page size needed to normalize it; otherwise "points".</summary>
    public static string UnitFor(string? contentType, IEnumerable<LocationMetadata?> locations)
    {
        if (!ViewerPdfContent.RequiresConversion(contentType)) return Points;
        return locations.Where(l => l is not null).All(l => CanNormalize(l!)) ? Normalized : Points;
    }

    public static bool CanNormalize(LocationMetadata l) => l.PageWidth is > 0m && l.PageHeight is > 0m;

    /// <summary>Divides the bounds by the page size and clamps to 0-1. The caller must have checked <see cref="CanNormalize"/>.</summary>
    public static LocationMetadata Normalize(LocationMetadata l)
    {
        var w = l.PageWidth!.Value;
        var h = l.PageHeight!.Value;
        // Page size is dropped: normalized values no longer depend on it.
        return new LocationMetadata
        {
            PageNumber = l.PageNumber,
            X = Clamp(l.X / w),
            Y = Clamp(l.Y / h),
            Width = Clamp(l.Width / w),
            Height = Clamp(l.Height / h)
        };
    }

    private static decimal Clamp(decimal v) => Math.Round(Math.Min(1m, Math.Max(0m, v)), 6);
}
