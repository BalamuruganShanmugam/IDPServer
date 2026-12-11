using BoldIdp.Domain;
using Microsoft.Extensions.Logging;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Parsing;

namespace BoldIdp.Infrastructure;

/// <summary>
/// The text lines of a PDF's own text layer with their boxes and the boxes of their words, in points, for placing field highlights. A PDF is
/// not OCR'd, so without this every field found in a large text object (the front of an ID card, the body of a contract) was highlighted with
/// that object's whole box. Each page's size in points is given as the line's "image" size: the extractor also reports PDF pages in points,
/// so the boxes are used as they are. A scanned PDF (no text layer) or an unreadable file gives no lines and the highlights keep the
/// extractor's boxes.
/// </summary>
internal static class PdfTextLayerReader
{
    /// <summary>Pages beyond this are not read: highlights on very long documents keep the extractor's boxes rather than slow processing.</summary>
    private const int MaxPages = 50;

    public static IReadOnlyList<OcrTextLine> Read(byte[] content, ILogger logger)
    {
        if (!IsPdf(content))
        {
            return [];
        }

        try
        {
            using var input = new MemoryStream(content, writable: false);
            var document = new PdfLoadedDocument(input);
            try
            {
                return ReadPages(document);
            }
            finally
            {
                document.Close(true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The PDF text layer could not be read; field highlights keep the extractor's boxes.");
            return [];
        }
    }

    private static List<OcrTextLine> ReadPages(PdfLoadedDocument document)
    {
        var result = new List<OcrTextLine>();
        for (var index = 0; index < document.Pages.Count && index < MaxPages; index++)
        {
            PdfPageBase page = document.Pages[index];
            var pageWidth = (decimal)page.Size.Width;
            var pageHeight = (decimal)page.Size.Height;
            page.ExtractText(out TextLineCollection collection);
            if (collection?.TextLine is null)
            {
                continue;
            }

            foreach (TextLine line in collection.TextLine)
            {
                if (string.IsNullOrWhiteSpace(line.Text) || line.Bounds.Width <= 0 || line.Bounds.Height <= 0)
                {
                    continue;
                }

                var words = (line.WordCollection ?? [])
                    .Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Bounds.Width > 0 && w.Bounds.Height > 0)
                    .Select(w => new OcrTextWord(w.Text.Trim(), (decimal)w.Bounds.X, (decimal)w.Bounds.Y, (decimal)w.Bounds.Width, (decimal)w.Bounds.Height))
                    .ToList();
                result.Add(new OcrTextLine(index + 1, line.Text.Trim(), (decimal)line.Bounds.X, (decimal)line.Bounds.Y, (decimal)line.Bounds.Width, (decimal)line.Bounds.Height,
                    pageWidth, pageHeight, words.Count > 0 ? words : null));
            }
        }

        return result;
    }

    private static bool IsPdf(byte[]? bytes) =>
        bytes is { Length: >= 5 } && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D' && bytes[3] == (byte)'F' && bytes[4] == (byte)'-';
}
