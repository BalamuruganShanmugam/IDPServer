using System.Text.RegularExpressions;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// A number field of the schema (Number, Decimal or Integer; a single field or a table column) holds a number or nothing. Shared by the
/// form, Save Draft, Approve and auto approval, so all of them say the same.
/// </summary>
public static partial class ReviewNumberCheck
{
    /// <summary><see cref="Index"/> is the position in the checked list.</summary>
    public sealed record Problem(int Index, string FieldName, string SchemaPath, int? RowIndex, string Message);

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
                || !definitions.TryGetValue(path, out var field)
                || field.DataType is not (FieldDataType.Number or FieldDataType.Decimal or FieldDataType.Integer)
                || IsNumber(fields[i].Value!)) continue;
            var row = placements[i].RowIndex;
            var value = fields[i].Value!.Trim();
            if (value.Length > 40) value = value[..40] + "…";
            problems.Add(new Problem(i, fields[i].Name, path, row, $"{field.DisplayName}{(row is null ? string.Empty : $" in row {row}")} must be a number. \"{value}\" is not a number."));
        }

        return problems;
    }

    /// <summary>The refusal for <paramref name="problems"/>: the first one is the message, all of them are listed per field.</summary>
    internal static ReviewDomainException Refusal(IReadOnlyList<Problem> problems) =>
        new(ReviewFailureKind.Validation, problems[0].Message, invalidFields: problems.Select(p => new InvalidFieldValue(p.FieldName, p.Message)).ToList());

    /// <summary>
    /// A number as documents write it: a sign or brackets, a currency sign or code, thousands separators, a decimal point or comma, a percent
    /// sign. Words before or after it make it text.
    /// </summary>
    internal static bool IsNumber(string value) => Number().IsMatch(value.Trim());

    [GeneratedRegex(@"^\(?\s*[-+−]?\s*(?:(?:[A-Z]{2,3}|Rs\.?)?\s*\p{Sc}?)\s*[-+−]?\s*(?:\d{1,3}(?:[\s.'’]\d{3})+(?:,\d+)?|\d{1,3}(?:[\s'’]\d{3})+(?:\.\d+)?|\d[\d,]*(?:\.\d+)?|\.\d+)\s*(?:%|/-|\p{Sc}|[A-Z]{3})?\s*[-+−]?\s*\)?$",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Number();
}
