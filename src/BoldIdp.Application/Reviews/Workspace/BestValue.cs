using System.Globalization;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// REQ-1 (FR-7D.7): a single-value field keeps exactly one value per document (per row or item where it repeats). When extraction
/// placed several values on the same field and row, the best one is kept and the others become candidates: stored for audit, but not
/// shown, checked, counted, exported or allowed to block approval. Ranking, in order: a non-empty value; a value that parses as the
/// field's type (a date for date fields, a number for number and currency fields); the highest confidence; the earliest in the
/// document (page, then extraction order). Pure and deterministic.
/// </summary>
public static class BestValue
{
    public readonly record struct Candidate(string? Value, decimal Confidence, int? Page);

    /// <summary>Indexes of the candidates that lose: every value placed on a field and row that already has a better one.</summary>
    public static IReadOnlySet<int> Losers(IReadOnlyList<Candidate> values, IReadOnlyList<ReviewFieldPlacement> placements, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(schema);
        var types = SchemaFieldStructure.Flatten(schema.Fields).ToDictionary(x => x.Path, x => x.Field.DataType, StringComparer.OrdinalIgnoreCase);
        var losers = new HashSet<int>();
        var groups = Enumerable.Range(0, values.Count)
            .Where(i => placements[i].SchemaPath is not null)
            .GroupBy(i => (Path: placements[i].SchemaPath!.ToLowerInvariant(), placements[i].RowIndex, placements[i].ItemIndex));
        foreach (var group in groups)
        {
            var members = group.ToList();
            if (members.Count < 2) continue;
            var type = types.TryGetValue(group.Key.Path, out var t) ? t : FieldDataType.String;
            var best = members
                .OrderByDescending(i => !string.IsNullOrWhiteSpace(values[i].Value))
                .ThenByDescending(i => ParsesAs(values[i].Value, type))
                .ThenByDescending(i => values[i].Confidence)
                .ThenBy(i => values[i].Page ?? int.MaxValue)
                .ThenBy(i => i)
                .First();
            losers.UnionWith(members.Where(i => i != best));
        }

        return losers;
    }

    /// <summary>Losers among stored extraction fields, judged on their own values (callers pass the original extraction).</summary>
    public static IReadOnlySet<Guid> LosingIds(IReadOnlyList<DocumentExtractionField> fields, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var placements = ReviewFieldStructure.Place(fields.Select(f => f.FieldName).ToList(), schema);
        var losers = Losers(fields.Select(f => new Candidate(f.FieldValue, f.Confidence, f.PageNumber)).ToList(), placements, schema);
        return losers.Select(i => fields[i].Id).ToHashSet();
    }

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy", "dd-MM-yyyy", "dd.MM.yyyy", "d MMM yyyy", "MMM d, yyyy", "d MMMM yyyy", "MMMM d, yyyy"];

    internal static bool ParsesAs(string? value, FieldDataType type)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return type switch
        {
            FieldDataType.Date => DateTime.TryParseExact(value.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _)
                || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _),
            FieldDataType.Number or FieldDataType.Decimal or FieldDataType.Integer or FieldDataType.Currency => SchemaPackages.ValidationRuleEngine.TryNumber(value, out _),
            FieldDataType.Boolean => value.Trim().ToLowerInvariant() is "true" or "false" or "yes" or "no" or "y" or "n" or "1" or "0",
            _ => true,
        };
    }
}
