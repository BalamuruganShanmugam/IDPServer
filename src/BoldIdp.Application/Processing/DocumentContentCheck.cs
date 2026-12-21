using BoldIdp.Domain;

namespace BoldIdp.Application.Processing;

/// <summary>
/// Raised when a document has nothing to process: it is empty, or every page is blank. The processor fails the document with this
/// message, and the message becomes the document's failure reason (shown on the Failed status).
/// </summary>
public sealed class DocumentContentEmptyException(string message) : Exception(message);

/// <summary>
/// Decides whether a document has any meaningful content once OCR and extraction have run. A blank page still comes back from the
/// extractor as a page, often with an empty image on it, so the presence of pages or images says nothing: only readable text counts
/// (the PDF's text layer, the OCR read of scanned pages, or the text of extracted fields, table cells and barcodes). Scanned documents
/// are judged after OCR, so a scan with readable text continues normally.
/// </summary>
public static class DocumentContentCheck
{
    public const string EmptyDocumentReason = "Document processing failed because the document is empty.";
    public const string BlankPageReason = "Document processing failed because no readable text or meaningful content was detected.";
    public const string BlankImageReason = "Document processing failed because the image contains no readable content.";
    public const string AllPagesBlankReason = "Document processing failed because all pages are blank.";

    /// <summary>The extractor's reason when it ran but returned nothing (its "no output" fallback).</summary>
    private const string NoOutputReason = "NoOutput";

    /// <summary>
    /// Readable text needs at least this many letters or digits. A blank scan can still OCR to a stray mark (a "|" or a single "l"),
    /// which is not content.
    /// </summary>
    private const int MinimumReadableCharacters = 2;

    /// <summary>
    /// The failure reason when the document has no meaningful content, otherwise null (the document continues as before).
    /// Null as well when the extractor itself failed: that is a different problem (an unreadable or corrupted file, or an extractor
    /// error), left to the existing handling.
    /// </summary>
    public static string? FailureReason(DocumentContext document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ContentBytes is null || document.ContentBytes.Length == 0)
        {
            return EmptyDocumentReason;
        }

        var extraction = document.ExtractionResult;
        if (extraction is null)
        {
            return null;
        }

        var metadata = extraction.Metadata;
        if (metadata.IsFallback && !string.Equals(metadata.FailureReason?.Split(';', 2)[0].Trim(), NoOutputReason, StringComparison.Ordinal))
        {
            return null;
        }

        if (HasReadableText(document))
        {
            return null;
        }

        if (IsRasterImage(document.ContentBytes))
        {
            return BlankImageReason;
        }

        var normalized = extraction.Normalized;
        var pageCount = Math.Max(normalized.Pages.Count, normalized.Metadata?.PageCount ?? 0);
        return pageCount switch
        {
            0 when !metadata.IsFallback => EmptyDocumentReason,
            > 1 => AllPagesBlankReason,
            _ => BlankPageReason,
        };
    }

    /// <summary>True when the OCR read or anything the extractor returned holds readable text. Images and empty boxes do not count.</summary>
    public static bool HasReadableText(DocumentContext document)
    {
        var normalized = document.ExtractionResult?.Normalized;
        var texts = new List<string?> { document.OcrResult?.RawText };
        if (normalized is not null)
        {
            texts.Add(normalized.Text);
            texts.AddRange(normalized.Objects.Select(o => o.Text));
            texts.AddRange(normalized.Fields.Select(f => f.Value));
            texts.AddRange(normalized.Tables.SelectMany(t => t.Rows).SelectMany(r => r.Cells).Select(c => c.Text));
            texts.AddRange(normalized.Barcodes.Select(b => b.Value));
            texts.AddRange(normalized.Entities.Select(e => e.Value));
        }

        // Business field values cover a fallback result, which carries OCR text as fields rather than as normalized text.
        if (document.ExtractionResult is { } extraction)
        {
            texts.AddRange(extraction.DetailedFields.Where(f => ConfidenceCalculator.IsBusinessField(f.Name)).Select(f => f.Value));
        }

        var readable = 0;
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            foreach (var c in text)
            {
                if (char.IsLetterOrDigit(c) && ++readable >= MinimumReadableCharacters) return true;
            }
        }

        return false;
    }

    private static bool IsRasterImage(byte[] bytes) =>
        StartsWith(bytes, 0x89, 0x50, 0x4E, 0x47) // PNG
        || StartsWith(bytes, 0xFF, 0xD8, 0xFF) // JPEG
        || StartsWith(bytes, 0x49, 0x49, 0x2A, 0x00) || StartsWith(bytes, 0x4D, 0x4D, 0x00, 0x2A) // TIFF
        || StartsWith(bytes, 0x42, 0x4D) // BMP
        || StartsWith(bytes, 0x47, 0x49, 0x46, 0x38); // GIF

    private static bool StartsWith(byte[] bytes, params byte[] prefix) => bytes.Length >= prefix.Length && bytes.AsSpan(0, prefix.Length).SequenceEqual(prefix);
}
