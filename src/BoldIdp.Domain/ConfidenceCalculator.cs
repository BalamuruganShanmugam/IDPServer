namespace BoldIdp.Domain;

/// <summary>
/// The single overall-confidence model shared by Documents, Review queue, Review workspace and the extraction summary.
/// Only real business fields with a value count; system/placeholder fields are excluded. Scores may arrive as 0-1 or 0-100.
/// </summary>
public static class ConfidenceCalculator
{
    private static readonly HashSet<string> NonBusinessFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "FileName", "File Name", "Document Type", "DocumentType", "File Size", "FileSize", "RawResult", "RawJson", "Metadata", "PageCount", "Page Count"
    };

    public static bool IsBusinessField(string? name) => !string.IsNullOrWhiteSpace(name) && !NonBusinessFields.Contains(name.Trim());

    /// <summary>Converts a 0-1 or 0-100 score to 0-1.</summary>
    public static decimal Normalize(decimal value) => Math.Clamp(value > 1m ? value / 100m : value, 0m, 1m);

    /// <summary>Mean normalized confidence (0-1, two decimals) of business fields that have a value; 0 when there are none.</summary>
    public static decimal Overall(IEnumerable<(string? Name, string? Value, decimal Confidence)> fields)
    {
        var scores = fields
            .Where(f => IsBusinessField(f.Name) && !string.IsNullOrEmpty(f.Value))
            .Select(f => Normalize(f.Confidence))
            .ToList();
        return scores.Count == 0 ? 0m : Math.Round(scores.Average(), 2, MidpointRounding.AwayFromZero);
    }
}
