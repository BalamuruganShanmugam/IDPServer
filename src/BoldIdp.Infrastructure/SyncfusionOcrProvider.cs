using System.Text;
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

        if (IsPdf(document.ContentBytes))
        {
            throw Fail(document, "OCR of PDF pages is not available here (it needs page rendering); the data extractor handles PDF text and scans.");
        }

        if (!IsRasterImage(document.ContentBytes))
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
            using var processor = new OCRProcessor { TessDataPath = tessData };
            processor.Settings.Language = _options.Language;
            using var input = new MemoryStream(document.ContentBytes, writable: false);
            var text = processor.PerformOCR(input, tessData, out OCRLayoutResult layout) ?? string.Empty;
            var words = layout?.Pages.Cast<Page>().Sum(page => page.Lines.Cast<Line>().Sum(line => line.Words.Count)) ?? 0;

            _logger.LogInformation(
                "OCR completed for DocumentId={DocumentId} FileName={FileName} Characters={Characters} Words={Words}",
                document.Id, document.FileName, text.Length, words);
            return Task.FromResult(new OcrResult(document.Id, ProviderName, text.Trim(), 0m));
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
