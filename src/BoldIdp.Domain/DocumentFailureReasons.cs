namespace BoldIdp.Domain;

/// <summary>
/// Business-friendly reasons for a document that cannot be processed at file level (IDP-273473). Users see these texts;
/// exception messages are logged and never shown. Both reasons are final: a review cannot repair the file and a reprocess
/// reads the same bytes, so only a newly uploaded file helps.
/// </summary>
public static class DocumentFailureReasons
{
    public const string NoExtractableContent = "NoExtractableContent";
    public const string InvalidOrCorruptedDocument = "InvalidOrCorruptedDocument";

    /// <summary>The audit metadata key that carries the reason code of a failed document.</summary>
    public const string MetadataKey = "failureReasonCode";

    public readonly record struct Reason(string Code, string Text, string Description, string NextStep);

    private static readonly IReadOnlyDictionary<string, Reason> Catalogue = new Dictionary<string, Reason>(StringComparer.Ordinal)
    {
        [NoExtractableContent] = new(NoExtractableContent, "No readable text detected",
            "The document does not contain any readable text or content that can be processed.",
            "Upload a new document with readable content."),
        [InvalidOrCorruptedDocument] = new(InvalidOrCorruptedDocument, "Invalid or Corrupted Document",
            "The uploaded file could not be opened or processed because it is damaged, incomplete, or invalid.",
            "Upload a new valid document.")
    };

    public static bool TryGet(string? code, out Reason reason)
    {
        if (code is not null && Catalogue.TryGetValue(code, out reason)) return true;
        reason = default;
        return false;
    }

    public static Reason Get(string code) => Catalogue[code];
}

/// <summary>Raised when the file itself cannot be processed (blank or corrupted). The processor turns it into a Failed document with a business reason.</summary>
/// <param name="reasonCode">The reason code of <see cref="DocumentFailureReasons"/>.</param>
/// <param name="text">What exactly was found, for the person ("all pages are blank"); without it the reason's own text is used.</param>
public sealed class DocumentFileFailureException(string reasonCode, string? text = null) : InvalidOperationException(text ?? DocumentFailureReasons.Get(reasonCode).Text)
{
    public string ReasonCode { get; } = reasonCode;
}
