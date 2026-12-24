using BoldIdp.Application.Processing;
using Microsoft.Extensions.Logging;
using Syncfusion.SmartDataExtractor;

namespace BoldIdp.Infrastructure;

/// <summary>Syncfusion <c>DetectDocumentType</c>, (returns the type name only).</summary>
public sealed class SyncfusionDocumentTypeDetector : ISmartDocumentTypeDetector
{
    private readonly ILogger<SyncfusionDocumentTypeDetector> _logger;

    public SyncfusionDocumentTypeDetector(ILogger<SyncfusionDocumentTypeDetector> logger) => _logger = logger;

    public string? Detect(byte[] content)
    {
        try
        {
            using var call = SyncfusionStreamCleanup.Track();
            using var stream = new MemoryStream(content, writable: false);
            var type = new DataExtractor().DetectDocumentType(stream);
            return string.IsNullOrWhiteSpace(type) || string.Equals(type, "Unknown", StringComparison.OrdinalIgnoreCase) ? null : type;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Syncfusion document type detection failed; the document stays Unknown.");
            return null;
        }
    }
}
