namespace BoldIdp.Application.Processing;

/// <summary>The one place the platform document vocabulary lives (spec section 3.1). Unrecognised values map to Unknown.</summary>
public static class VocabularyNormalizer
{
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<string> Canonical =
        ["Invoice", "Purchase Order", "Bank Statement", "Receipt", "Tax Document", "ID Card", "Passport", "Unknown"];

    /// <summary>Types only the Smart Data Extractor detector reports. They are kept as the document type, with the fallback schema.</summary>
    public static readonly IReadOnlyList<string> DetectorOnly = ["Contract", "LeaseAgreement", "InsuranceClaim", "Form"];

    /// <summary>Like <see cref="Normalize"/>, but also keeps the detector-only types.</summary>
    public static string NormalizeDetected(string? value)
    {
        var normalized = Normalize(value);
        if (normalized != Unknown || string.IsNullOrWhiteSpace(value)) return normalized;
        return DetectorOnly.FirstOrDefault(c => string.Equals(c, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Unknown;
    }

    /// <summary>Case- and whitespace-insensitive match against <see cref="Canonical"/>; anything else is <see cref="Unknown"/>.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Unknown;
        var collapsed = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Canonical.FirstOrDefault(c => string.Equals(c, collapsed, StringComparison.OrdinalIgnoreCase)) ?? Unknown;
    }
}
