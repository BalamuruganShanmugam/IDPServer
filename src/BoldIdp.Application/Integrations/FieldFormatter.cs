namespace BoldIdp.Application.Integrations;

using System.Globalization;

/// <summary>
/// Per-field export formats: "number:2" (decimal places), "date:yyyy-MM-dd", "upper", "lower", "trim".
/// A value that cannot be formatted is sent unchanged.
/// </summary>
public static class FieldFormatter
{
    public static object? Apply(object? value, string? format)
    {
        if (value is null || string.IsNullOrWhiteSpace(format)) return value;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var f = format.Trim();
        if (f.StartsWith("number:", StringComparison.OrdinalIgnoreCase) && int.TryParse(f[7..], out var places) && places is >= 0 and <= 10)
        {
            var cleaned = text.Replace(",", string.Empty).Trim();
            if (!decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, CultureInfo.InvariantCulture, out var n)) return value;
            // "Number, 2 decimals" always has two decimals (1250 -> 1250.00): the rounded value is re-read with exactly that scale.
            var rounded = Math.Round(n, places, MidpointRounding.AwayFromZero);
            return decimal.Parse(rounded.ToString("F" + places, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        if (f.StartsWith("date:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString(f[5..], CultureInfo.InvariantCulture) : value;
            }
            catch (FormatException)
            {
                return value;
            }
        }

        return f.ToLowerInvariant() switch
        {
            "upper" => text.ToUpperInvariant(),
            "lower" => text.ToLowerInvariant(),
            "trim" => text.Trim(),
            _ => value,
        };
    }

    /// <summary>The column type used when a column has to be created for a field with this format.</summary>
    public static string SqlTypeFor(string? format, bool postgres, string textType)
    {
        var f = (format ?? string.Empty).Trim();
        if (f.StartsWith("number:", StringComparison.OrdinalIgnoreCase) && int.TryParse(f[7..], out var places) && places is >= 0 and <= 10)
            return postgres ? $"numeric(18,{places})" : $"decimal(18,{places})";
        if (f.Equals("date:yyyy-MM-dd", StringComparison.OrdinalIgnoreCase)) return "date";
        return textType;
    }
}
