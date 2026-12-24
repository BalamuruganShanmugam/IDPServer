using System.Text;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Syncfusion.OCRProcessor;

namespace BoldIdp.Infrastructure;

/// <summary>OCR settings. <see cref="TessDataPath"/> defaults to the <c>runtimes/tessdata</c> folder the Syncfusion OCR package copies next to the application.</summary>
public sealed class OcrOptions
{
    public const string SectionName = "Ocr";

    public string? TessDataPath { get; init; }

    public string Language { get; init; } = "eng";
}

/// <summary>
/// Real OCR through Syncfusion's Tesseract engine (<see cref="OCRProcessor"/>). Verified against a rendered scan: it returns the document's actual
/// text and per-word layout. The previous implementation returned the file name, content type and size, plus a text preview for plain-text files,
/// with a fixed 0.98 confidence, which looked like OCR and was not.
/// <para>
/// Supported input is a raster image (PNG, JPEG, TIFF, BMP). A PDF is not rasterised here: rendering needs native imaging libraries that are not
/// guaranteed on every host, so a PDF yields <see cref="OcrUnavailableException"/> with that reason instead of a guess. The data extractor reads PDF
/// text layers and runs its own OCR on scans, so the PDF path does not depend on this class.
/// </para>
/// The engine's layout result carries text and position per word but no confidence, so the result's confidence is 0 meaning "not reported", never the
/// old fixed 0.98. A blank page is a valid empty result, not a failure.
/// </summary>
public sealed class SyncfusionOcrProvider : IOcrProvider
{
    public const string ProviderName = "SyncfusionOcrProvider";

    private static readonly (string Name, byte[] Magic)[] ImageSignatures =
    [
        ("PNG", [0x89, 0x50, 0x4E, 0x47]),
        ("JPEG", [0xFF, 0xD8, 0xFF]),
        ("TIFF", [0x49, 0x49, 0x2A, 0x00]),
        ("TIFF", [0x4D, 0x4D, 0x00, 0x2A]),
        ("BMP", [0x42, 0x4D]),
        ("GIF", [0x47, 0x49, 0x46, 0x38])
    ];

    /// <summary>A scanned PDF with more pages than this is not OCR'd: OCR time grows with every page.</summary>
    private const int MaxScannedPdfPages = 50;

    private readonly OcrOptions _options;
    private readonly ILogger<SyncfusionOcrProvider> _logger;

    public SyncfusionOcrProvider(IOptions<OcrOptions>? options = null, ILogger<SyncfusionOcrProvider>? logger = null)
    {
        _options = options?.Value ?? new OcrOptions();
        _logger = logger ?? NullLogger<SyncfusionOcrProvider>.Instance;
    }

    public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        if (document.ContentBytes.Length == 0)
        {
            throw Fail(document, "The document has no content to read.");
        }

        // A PDF with a text layer is read from that layer (PdfTextLayerReader); only a scanned PDF (no text layer) is OCR'd.
        if (IsPdf(document.ContentBytes) && PdfTextLayerReader.Read(document.ContentBytes, _logger).Count > 0)
        {
            throw Fail(document, "The PDF has a text layer, so it is read from that layer and not OCR'd.");
        }

        if (!IsPdf(document.ContentBytes) && !IsRasterImage(document.ContentBytes))
        {
            throw Fail(document, "The content is not a supported image (PNG, JPEG, TIFF, BMP or GIF).");
        }

        var tessData = ResolveTessDataPath();
        if (!Directory.Exists(tessData) || !File.Exists(Path.Combine(tessData, _options.Language + ".traineddata")))
        {
            throw Fail(document, $"The OCR language data '{_options.Language}.traineddata' was not found in '{tessData}'.");
        }

        try
        {
            using var call = SyncfusionStreamCleanup.Track();
            using var processor = new OCRProcessor { TessDataPath = tessData };
            processor.Settings.Language = _options.Language;
            using var input = new MemoryStream(document.ContentBytes, writable: false);
            string text;
            OCRLayoutResult layout;
            if (IsPdf(document.ContentBytes))
            {
                // A scanned PDF: the engine reads the page images and reports boxes on its own page rectangle (see ReadLines).
                var pdf = new Syncfusion.Pdf.Parsing.PdfLoadedDocument(input);
                try
                {
                    if (pdf.Pages.Count > MaxScannedPdfPages)
                    {
                        throw Fail(document, $"The scanned PDF has more than {MaxScannedPdfPages} pages, so it is not OCR'd.");
                    }

                    text = processor.PerformOCR(pdf, tessData, out layout) ?? string.Empty;
                }
                finally
                {
                    pdf.Close(true);
                }
            }
            else
            {
                text = processor.PerformOCR(input, tessData, out layout) ?? string.Empty;
            }

            var words = layout?.Pages.Cast<Page>().Sum(page => page.Lines.Cast<Line>().Sum(line => line.Words.Count)) ?? 0;

            var lines = ReadLines(layout, ImageSize(document.ContentBytes));

            _logger.LogInformation(
                "OCR completed for DocumentId={DocumentId} FileName={FileName} Characters={Characters} Words={Words} Lines={Lines}",
                document.Id, document.FileName, text.Length, words, lines.Count);
            return Task.FromResult(new OcrResult(document.Id, ProviderName, text.Trim(), 0m) { Lines = lines });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "OCR failed for DocumentId={DocumentId} FileName={FileName} FileType={FileType} ErrorType={ErrorType} ErrorMessage={ErrorMessage}",
                document.Id, document.FileName, document.ContentType, ex.GetType().Name, ex.Message);
            throw new OcrUnavailableException($"OCR failed for '{document.FileName}': {ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Reads an image again with the page treated as one block of text, line by line across its full width. The normal reading finds columns and
    /// regions first, and on a page with white text on dark bands it cut words ("PO TOTAL" read as "POT", a "TOTAL" column header as "L"); the
    /// one-block reading read those pages fully. Used only for a page the data extractor returned as one page-sized table, where these lines
    /// replace it (see <see cref="OcrGridPages"/>). Returns no lines for anything but a single raster image, or when OCR fails.
    /// </summary>
    public IReadOnlyList<OcrTextLine> ReadLinesAsOneBlock(DocumentContext document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ContentBytes.Length == 0 || IsPdf(document.ContentBytes) || !IsRasterImage(document.ContentBytes))
        {
            return [];
        }

        var tessData = ResolveTessDataPath();
        if (!Directory.Exists(tessData) || !File.Exists(Path.Combine(tessData, _options.Language + ".traineddata")))
        {
            return [];
        }

        try
        {
            using var call = SyncfusionStreamCleanup.Track();
            using var processor = new OCRProcessor { TessDataPath = tessData };
            processor.Settings.Language = _options.Language;
            processor.Settings.PageSegment = PageSegMode.SingleBlock;
            using var input = new MemoryStream(document.ContentBytes, writable: false);
            processor.PerformOCR(input, tessData, out OCRLayoutResult layout);
            // This reading reports positions on a slightly different scale (4.8% larger on the purchase orders); the normal reading's lines,
            // which match the page, set the scale.
            var lines = OcrLineFields.AlignTo(ReadLines(layout, ImageSize(document.ContentBytes)), document.OcrResult?.Lines);
            _logger.LogInformation("One-block OCR read {Lines} line(s) for DocumentId={DocumentId}", lines.Count, document.Id);
            return lines;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "One-block OCR failed for DocumentId={DocumentId}; the extractor's reading is kept", document.Id);
            return [];
        }
    }

    /// <summary>
    /// Each OCR line's text and box (image pixels), for placing field highlights. The box is read from the line, or else from its words. The
    /// layout types are read by property name so a change in the OCR package's geometry types costs the highlights, never the OCR text.
    /// The OCR layout fills its rectangles as left, top, right, bottom (an invoice line read 222, 375, 656, 396); that is detected from the
    /// boxes themselves (bottom below top on every line) and converted to left, top, width, height.
    /// </summary>
    private IReadOnlyList<OcrTextLine> ReadLines(OCRLayoutResult? layout, (decimal Width, decimal Height)? imageSize)
    {
        var pageSizes = new Dictionary<int, (decimal Width, decimal Height)>();
        var raw = new List<(int Page, string Text, (decimal A, decimal B, decimal C, decimal D) Box, List<(string Text, (decimal A, decimal B, decimal C, decimal D) Box)> Words)>();
        if (layout?.Pages is null)
        {
            return [];
        }

        try
        {
            // The engine may enlarge the image before reading it (a 1600 x 3200 receipt came back on a 2600 x 5200 page): boxes are in the
            // page rectangle the layout reports, not in the pixels of the file.
            var pageNumber = 0;
            foreach (var page in layout.Pages.Cast<Page>())
            {
                pageNumber++;
                if (ReadBox(page) is { Width: > 0, Height: > 0 } pageBox)
                {
                    pageSizes[pageNumber] = (pageBox.Width, pageBox.Height);
                }

                foreach (var line in page.Lines.Cast<Line>())
                {
                    var words = line.Words.Cast<object>().Select(w => (Text: ReadText(w), Box: ReadBox(w))).ToList();
                    var text = ReadText(line);
                    var wordTexts = words.Select(w => w.Text?.Trim()).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                    // The one-block reading gives line text with the spaces dropped ("PONumber:DS-PO-2024-0417"); its words are right, so the
                    // line is rebuilt from them. A line whose text kept its spaces is used as it is.
                    if (string.IsNullOrWhiteSpace(text) || (wordTexts.Count > 1 && !text.Trim().Contains(' ')))
                    {
                        text = string.Join(' ', wordTexts);
                    }

                    var box = ReadBox(line) ?? Union(words.Select(w => w.Box));
                    if (!string.IsNullOrWhiteSpace(text) && box is { } b)
                    {
                        // The words keep their own boxes, so a highlight can cover just the value's words.
                        var wordBoxes = words.Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Box is not null)
                            .Select(w => (w.Text!.Trim(), (w.Box!.Value.X, w.Box.Value.Y, w.Box.Value.Width, w.Box.Value.Height)))
                            .ToList();
                        raw.Add((pageNumber, text.Trim(), (b.X, b.Y, b.Width, b.Height), wordBoxes));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "OCR line positions could not be read; field highlights keep the extractor's boxes.");
            return [];
        }

        if (raw.Count == 0)
        {
            return [];
        }

        // Left, top, right, bottom: every line's fourth number is below its second. As left, top, width, height that would mean every line is
        // taller than its distance from the top of the page, which only lines at the very top can be.
        var rightBottom = raw.Count(r => r.Box.D > r.Box.B && r.Box.C > r.Box.A) >= raw.Count * 0.9;
        var result = new List<OcrTextLine>(raw.Count);
        foreach (var (page, text, (a, b, c, d), wordBoxes) in raw)
        {
            var (width, height) = rightBottom ? (c - a, d - b) : (c, d);
            if (width > 0 && height > 0)
            {
                // Word rectangles use the same convention as the line rectangles of the same layout.
                var words = wordBoxes
                    .Select(w => (w.Text, w.Item2.A, w.Item2.B, W: rightBottom ? w.Item2.C - w.Item2.A : w.Item2.C, H: rightBottom ? w.Item2.D - w.Item2.B : w.Item2.D))
                    .Where(w => w.W > 0 && w.H > 0)
                    .Select(w => new OcrTextWord(w.Text, w.A, w.B, w.W, w.H))
                    .ToList();
                var size = pageSizes.TryGetValue(page, out var pageSize) ? pageSize : imageSize;
                result.Add(new OcrTextLine(page, text, a, b, width, height, size?.Width, size?.Height, words.Count > 0 ? words : null));
            }
        }

        return result;
    }

    /// <summary>Pixel size of a PNG, GIF, BMP or JPEG from its header; null for other formats or an unreadable header.</summary>
    internal static (decimal Width, decimal Height)? ImageSize(byte[] bytes)
    {
        try
        {
            if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                return (BigEndian(bytes, 16), BigEndian(bytes, 20));
            }

            if (bytes.Length >= 10 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
            {
                return (bytes[6] | (bytes[7] << 8), bytes[8] | (bytes[9] << 8));
            }

            if (bytes.Length >= 26 && bytes[0] == 0x42 && bytes[1] == 0x4D)
            {
                return (Math.Abs(BitConverter.ToInt32(bytes, 18)), Math.Abs(BitConverter.ToInt32(bytes, 22)));
            }

            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                var i = 2;
                while (i + 9 < bytes.Length && bytes[i] == 0xFF)
                {
                    var marker = bytes[i + 1];
                    var length = (bytes[i + 2] << 8) | bytes[i + 3];
                    // Start-of-frame markers carry the size; C4 (huffman), C8 and CC (arithmetic) are not frames.
                    if (marker is >= 0xC0 and <= 0xCF && marker is not 0xC4 and not 0xC8 and not 0xCC)
                    {
                        return ((bytes[i + 7] << 8) | bytes[i + 8], (bytes[i + 5] << 8) | bytes[i + 6]);
                    }

                    i += 2 + length;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
        {
        }

        return null;

        static decimal BigEndian(byte[] b, int at) => ((uint)b[at] << 24) | ((uint)b[at + 1] << 16) | ((uint)b[at + 2] << 8) | b[at + 3];
    }

    private static string? ReadText(object item) => item.GetType().GetProperty("Text")?.GetValue(item) as string;

    private static (decimal X, decimal Y, decimal Width, decimal Height)? ReadBox(object item)
    {
        var rectangle = (item.GetType().GetProperty("Rectangle") ?? item.GetType().GetProperty("Bounds"))?.GetValue(item);
        if (rectangle is null)
        {
            return null;
        }

        decimal? Number(string name)
        {
            var value = rectangle.GetType().GetProperty(name)?.GetValue(rectangle);
            return value is null ? null : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (Number("X") is { } x && Number("Y") is { } y && Number("Width") is { } width && Number("Height") is { } height)
        {
            return (x, y, width, height);
        }

        if (Number("Left") is { } left && Number("Top") is { } top && Number("Right") is { } right && Number("Bottom") is { } bottom)
        {
            return (left, top, right - left, bottom - top);
        }

        return null;
    }

    private static (decimal X, decimal Y, decimal Width, decimal Height)? Union(IEnumerable<(decimal X, decimal Y, decimal Width, decimal Height)?> boxes)
    {
        var known = boxes.Where(b => b is not null).Select(b => b!.Value).ToList();
        if (known.Count == 0)
        {
            return null;
        }

        var left = known.Min(b => b.X);
        var top = known.Min(b => b.Y);
        return (left, top, known.Max(b => b.X + b.Width) - left, known.Max(b => b.Y + b.Height) - top);
    }

    private OcrUnavailableException Fail(DocumentContext document, string reason)
    {
        _logger.LogWarning(
            "OCR not performed for DocumentId={DocumentId} FileName={FileName} FileType={FileType}: {Reason}",
            document.Id, document.FileName, document.ContentType, reason);
        return new OcrUnavailableException(reason);
    }

    private string ResolveTessDataPath() =>
        !string.IsNullOrWhiteSpace(_options.TessDataPath)
            ? Path.GetFullPath(_options.TessDataPath)
            : Path.Combine(AppContext.BaseDirectory, "runtimes", "tessdata");

    private static bool IsPdf(byte[] bytes) =>
        bytes.Length >= 5 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D' && bytes[3] == (byte)'F' && bytes[4] == (byte)'-';

    private static bool IsRasterImage(byte[] bytes) =>
        ImageSignatures.Any(signature => bytes.Length >= signature.Magic.Length && bytes.AsSpan(0, signature.Magic.Length).SequenceEqual(signature.Magic));
}
