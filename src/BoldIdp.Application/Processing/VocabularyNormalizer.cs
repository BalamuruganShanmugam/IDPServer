namespace BoldIdp.Application.Processing;

/// <summary>The one place the platform document vocabulary lives (spec section 3.1). Unrecognised values map to Unknown.</summary>
public static class VocabularyNormalizer
{
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<string> Canonical =
        ["Invoice", "Purchase Order", "Bank Statement", "Receipt", "Tax Document", "ID Card", "Passport", "Unknown"];

    /// <summary>Case- and whitespace-insensitive match against <see cref="Canonical"/>; anything else is <see cref="Unknown"/>.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Unknown;
        var collapsed = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Canonical.FirstOrDefault(c => string.Equals(c, collapsed, StringComparison.OrdinalIgnoreCase)) ?? Unknown;
    }
}
