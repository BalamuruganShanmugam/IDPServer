using BoldIdp.Domain;

namespace BoldIdp.Application.Processing;

/// <summary>
/// File-level checks that decide a document can never be processed (IDP-273473). Only what the bytes prove is reported;
/// anything else (other file types, password-protected PDFs) is left to the existing pipeline.
/// </summary>
public static class DocumentFileInspector
{
    private static readonly (string Name, byte[] Magic)[] ImageSignatures =
    [
        ("image/png", [0x89, 0x50, 0x4E, 0x47]),
        ("image/jpeg", [0xFF, 0xD8, 0xFF]),
        ("image/tiff", [0x49, 0x49, 0x2A, 0x00]),
        ("image/tiff", [0x4D, 0x4D, 0x00, 0x2A]),
        ("image/bmp", [0x42, 0x4D]),
        ("image/gif", [0x47, 0x49, 0x46, 0x38])
    ];

    private const int EofWindow = 1024;

    /// <summary>The reason code when the file is damaged, incomplete or not what it claims to be; otherwise null.</summary>
    public static string? FindCorruption(byte[] bytes, string? contentType)
    {
        if (bytes.Length == 0) return DocumentFailureReasons.InvalidOrCorruptedDocument;

        var type = contentType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (type.Contains("pdf", StringComparison.Ordinal))
        {
            // A PDF starts with %PDF- and ends with %%EOF; a missing header or end marker means a bad or partly uploaded file.
            return StartsWith(bytes, "%PDF-"u8) && ContainsEofMarker(bytes) ? null : DocumentFailureReasons.InvalidOrCorruptedDocument;
        }

        if (type.StartsWith("image/", StringComparison.Ordinal))
        {
            var expected = ImageSignatures.Where(s => s.Name == type || (type == "image/jpg" && s.Name == "image/jpeg")).ToArray();
            if (expected.Length == 0) return null; // image type we cannot verify: leave it to the pipeline
            return expected.Any(s => StartsWith(bytes, s.Magic)) ? null : DocumentFailureReasons.InvalidOrCorruptedDocument;
        }

        return null;
    }

    /// <summary>
    /// The reason code when extraction found nothing at all: no text from OCR, none from the extractor, and no field, table, form field,
    /// object or barcode. File name, type and size never count as content.
    /// </summary>
    public static string? FindEmptyContent(DocumentContext document)
    {
        if (!string.IsNullOrWhiteSpace(document.OcrResult?.RawText)) return null;

        var extraction = document.ExtractionResult;
        if (extraction is null) return null;

        var n = extraction.Normalized;
        var hasBusinessFields = n.Fields.Any(f => ConfidenceCalculator.IsBusinessField(f.Name) && !string.IsNullOrWhiteSpace(f.Value));
        var hasObjectText = n.Objects.Any(o => !string.IsNullOrWhiteSpace(o.Text));
        var hasContent = !string.IsNullOrWhiteSpace(n.Text) || hasBusinessFields || n.Tables.Count > 0 || n.Entities.Count > 0
            || hasObjectText || n.FormFields.Count > 0 || n.Barcodes.Count > 0;
        return hasContent ? null : DocumentFailureReasons.NoExtractableContent;
    }

    private static bool StartsWith(byte[] bytes, ReadOnlySpan<byte> prefix) => bytes.AsSpan().StartsWith(prefix);

    private static bool ContainsEofMarker(byte[] bytes)
    {
        var tail = bytes.AsSpan(Math.Max(0, bytes.Length - EofWindow));
        return tail.IndexOf("%%EOF"u8) >= 0;
    }
}
