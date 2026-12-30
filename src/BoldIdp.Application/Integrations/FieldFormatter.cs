namespace BoldIdp.Application.Integrations;

using System.Globalization;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

/// <summary>
/// Value conversions for database export. A column's conversion comes from the schema type of its field:
/// "number", "integer", "date" and "boolean" turn the reviewed text into a typed value ("$1,250.00" -> 1250.00, "15/01/2026" -> 2026-01-15).
/// Blank text becomes null; text that cannot be read is passed unchanged, so the database reports it instead of losing it.
/// The older display formats ("number:2", "date:yyyy-MM-dd", "upper", "lower", "trim") are still understood.
/// </summary>
public static partial class FieldFormatter
{
    public const string NumberType = "number";
    public const string IntegerType = "integer";
    public const string DateType = "date";
    public const string BooleanType = "boolean";

    /// <summary>The conversion for a schema field type; null for text (sent as reviewed).</summary>
    public static string? TypeFor(FieldDataType? type) => type switch
    {
        FieldDataType.Number or FieldDataType.Decimal => NumberType,
        FieldDataType.Integer => IntegerType,
        FieldDataType.Date => DateType,
        FieldDataType.Boolean => BooleanType,
        _ => null,
    };

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd",
        "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "d.M.yyyy",
        "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd MMMM yyyy", "d MMMM yyyy",
        "MMM d, yyyy", "MMMM d, yyyy", "MMM dd, yyyy", "MMMM dd, yyyy",
        "MM/dd/yyyy", "M/d/yyyy",
    ];

    public static object? Apply(object? value, string? format)
    {
        if (value is null || string.IsNullOrWhiteSpace(format)) return value;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var f = format.Trim();

        switch (f.ToLowerInvariant())
        {
            case NumberType: return value is decimal ? value : string.IsNullOrWhiteSpace(text) ? null : ParseNumber(text) is { } n ? n : value;
            case IntegerType: return string.IsNullOrWhiteSpace(text) ? null : ParseNumber(text) is { } i ? decimal.ToInt64(Math.Round(i, 0, MidpointRounding.AwayFromZero)) : value;
            case DateType: return value is DateTime ? value : string.IsNullOrWhiteSpace(text) ? null : ParseDate(text) is { } d ? d : value;
            case BooleanType: return value is bool ? value : string.IsNullOrWhiteSpace(text) ? null : ParseBoolean(text) is { } b ? b : value;
        }

        if (f.StartsWith("number:", StringComparison.OrdinalIgnoreCase) && int.TryParse(f[7..], out var places) && places is >= 0 and <= 10)
        {
            if (ParseNumber(text) is not { } n) return value;
            // "Number, 2 decimals" always has two decimals (1250 -> 1250.00): the rounded value is re-read with exactly that scale.
            var rounded = Math.Round(n, places, MidpointRounding.AwayFromZero);
            return decimal.Parse(rounded.ToString("F" + places, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        if (f.StartsWith("date:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return ParseDate(text) is { } d ? d.ToString(f[5..], CultureInfo.InvariantCulture) : value;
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

    /// <summary>"$1,250.00", "1 250", "(30.00)" and "30.00-" read as numbers; anything else is null.</summary>
    /// <summary>
    /// The number in a value as written on a document: "INR 1,200.00", "$ 1,250.50", "(300.00)", "45.00-". The first number is read
    /// and the words around it are ignored, so stray text after it ("1,200.00 library.") does not make the value unreadable.
    /// </summary>
    public static decimal? ParseNumber(string text)
    {
        var t = text.Trim();
        var match = FirstNumber().Match(t);
        if (!match.Success) return null;
        var digits = match.Groups["n"].Value.Replace(",", string.Empty).Replace(" ", string.Empty).Replace("\u00A0", string.Empty);
        if (!decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return null;
        var after = t[(match.Index + match.Length)..].TrimStart();
        var negative = match.Groups["sign"].Value is "-" or "(" || after.StartsWith('-') || (t.StartsWith('(') && t.EndsWith(')'));
        return negative && n > 0 ? -n : n;
    }

    [GeneratedRegex(@"(?:(?<![A-Za-z0-9])(?<sign>[-(]))?\s*(?<n>\d+(?:[,\u00A0 ]\d{3})*(?:,\d+)*(?:\.\d+)?|\.\d+)")]
    private static partial Regex FirstNumber();

    /// <summary>ISO dates first, then day-first, then month-first forms; null when none fits.</summary>
    public static DateTime? ParseDate(string text)
    {
        var t = text.Trim();
        if (DateTime.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var exact)) return exact;
        // A time after the date must not change how the date is read: "05/03/2026 10:30" is 5 March, like "05/03/2026".
        if (SplitTime(t) is var (date, time) && DateTime.TryParseExact(date, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var day)) return day.Date + time;
        return DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var loose) ? loose : null;
    }

    /// <summary>"15/03/2026 10:30" as its date text and its time; null when the text does not end with a time after something else.</summary>
    internal static (string Date, TimeSpan Time)? SplitTime(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(\S.*?)(?:,\s*|\s+)(\d{1,2}:\d{2}(?::\d{2})?(?:\s*[AaPp][Mm])?)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return match.Success && DateTime.TryParse(match.Groups[2].Value, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var time)
            ? (match.Groups[1].Value, time.TimeOfDay)
            : null;
    }

    public static bool? ParseBoolean(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "y" or "1" or "x" or "checked" or "selected" or "on" => true,
        "false" or "no" or "n" or "0" or "unchecked" or "not selected" or "off" => false,
        _ => null,
    };

    /// <summary>The column type used when a column has to be created for a field with this conversion.</summary>
    public static string SqlTypeFor(string? format, bool postgres, string textType)
    {
        var f = (format ?? string.Empty).Trim().ToLowerInvariant();
        switch (f)
        {
            case NumberType: return postgres ? "numeric(18,4)" : "decimal(18,4)";
            case IntegerType: return "bigint";
            case DateType: return "date";
            case BooleanType: return postgres ? "boolean" : "bit";
        }

        if (f.StartsWith("number:", StringComparison.Ordinal) && int.TryParse(f[7..], out var places) && places is >= 0 and <= 10)
            return postgres ? $"numeric(18,{places})" : $"decimal(18,{places})";
        if (f == "date:yyyy-mm-dd") return "date";
        return textType;
    }

    /// <summary>A typed value written into a text column: the plain invariant form (2026-01-15, 1250.5, true).</summary>
    public static object? AsText(object? value) => value switch
    {
        null => null,
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value,
    };
}
