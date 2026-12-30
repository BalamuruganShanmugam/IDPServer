using System.Globalization;
using System.Text.RegularExpressions;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// A number field of the schema (Number, Decimal or Integer; a single field or a table column) holds a number or nothing, and a date field
/// a date or nothing. Shared by the form, Save Draft, Approve and auto approval, so all of them say the same.
/// </summary>
public static partial class ReviewTypeCheck
{
    /// <summary><see cref="Index"/> is the position in the checked list, <see cref="Kind"/> what the field must hold: "number" or "date".</summary>
    public sealed record Problem(int Index, string FieldName, string SchemaPath, int? RowIndex, string Message, string Kind);

    public static IReadOnlyList<Problem> Problems(SchemaDefinition schema, IReadOnlyList<(string Name, string? Value)> fields)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(fields);
        var definitions = SchemaFieldStructure.Flatten(schema.Fields).ToDictionary(x => x.Path, x => x.Field, StringComparer.OrdinalIgnoreCase);
        var placements = ReviewFieldStructure.Place(fields.Select(f => f.Name).ToList(), schema);
        var problems = new List<Problem>();
        for (var i = 0; i < fields.Count; i++)
        {
            if (placements[i].SchemaPath is not { } path || string.IsNullOrWhiteSpace(fields[i].Value)
                || !definitions.TryGetValue(path, out var field)) continue;
            var kind = field.DataType switch
            {
                FieldDataType.Number or FieldDataType.Decimal or FieldDataType.Integer when !IsNumber(fields[i].Value!) => "number",
                FieldDataType.Date when !IsDate(fields[i].Value!) => "date",
                _ => null
            };
            if (kind is null) continue;
            var row = placements[i].RowIndex;
            var value = fields[i].Value!.Trim();
            if (value.Length > 40) value = value[..40] + "…";
            problems.Add(new Problem(i, fields[i].Name, path, row, $"{field.DisplayName}{(row is null ? string.Empty : $" in row {row}")} must be a {kind}. \"{value}\" is not a {kind}.", kind));
        }

        return problems;
    }

    /// <summary>The refusal for <paramref name="problems"/>: the first one is the message, all of them are listed per field.</summary>
    internal static ReviewDomainException Refusal(IReadOnlyList<Problem> problems) =>
        new(ReviewFailureKind.Validation, problems[0].Message, invalidFields: problems.Select(p => new InvalidFieldValue(p.FieldName, p.Message, p.Kind == "date" ? "NotADate" : "NotANumber")).ToList());

    /// <summary>
    /// A number as documents write it: a sign or brackets, a currency sign or code, thousands separators, a decimal point or comma, a percent
    /// sign. Words before or after it make it text.
    /// </summary>
    internal static bool IsNumber(string value) => Number().IsMatch(value.Trim());

    // Written forms the exports' own reader does not know: two-digit years and dates without separators.
    private static readonly string[] MoreDateFormats =
    [
        "d/M/yy", "d-M-yy", "d.M.yy", "M/d/yy", "M-d-yy", "M-d-yyyy", "M.d.yyyy", "d MMM yy", "d-MMM-yy", "d MMMM yy", "MMM d yyyy", "MMMM d yyyy",
        "yyyy.M.d", "yyyyMMdd", "ddMMyyyy", "MMddyyyy", "yyMMdd", "ddMMyy", "MMddyy",
    ];

    /// <summary>A calendar date as documents write it, day or month first, month names in English. A time alone or words around it make it text.</summary>
    internal static bool IsDate(string value)
    {
        var text = Weekday().Replace(value.Trim(), string.Empty);
        text = Ordinal().Replace(text, "$1");
        text = Sept().Replace(text, "Sep");
        return !TimeOnly().IsMatch(text)
            && (FieldFormatter.ParseDate(text) is not null
                || DateTime.TryParseExact(FieldFormatter.SplitTime(text)?.Date ?? text, MoreDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _));
    }

    [GeneratedRegex(@"^(?:mon|tues?|wed(?:nes)?|thu(?:rs)?|fri|sat(?:ur)?|sun)(?:day)?\.?,?\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Weekday();

    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)\b(?:\s+of\b)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ordinal();

    [GeneratedRegex(@"\bsept\b\.?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Sept();

    [GeneratedRegex(@"^\d{1,2}:\d{2}", RegexOptions.CultureInvariant)]
    private static partial Regex TimeOnly();

    [GeneratedRegex(@"^\(?\s*[-+−]?\s*(?:(?:[A-Z]{2,3}|Rs\.?)?\s*\p{Sc}?)\s*[-+−]?\s*(?:\d{1,3}(?:[\s.'’]\d{3})+(?:,\d+)?|\d{1,3}(?:[\s'’]\d{3})+(?:\.\d+)?|\d[\d,]*(?:\.\d+)?|\.\d+)\s*(?:%|/-|\p{Sc}|[A-Z]{3})?\s*[-+−]?\s*\)?$",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Number();
}
