using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Ai;

/// <summary>A value the LLM returned, found in the document: the document's own text, how well it matched, and where it is.</summary>
public sealed record AiGrounded(string Value, decimal Score, AiTextEntry Entry, AiBox? Box);

/// <summary>
/// Grounding (requirements FR-4): an LLM value is used only if it is found in the document. Scores: exactly in the cited line or cell 1.00;
/// in the cited line ignoring case, spaces and punctuation 0.90; exactly in another line of the same page 0.80; not found: rejected.
/// The value kept is always the document's text, and its box is the words that hold it (or the line's box). Pure.
/// </summary>
public static class AiGrounding
{
    public const decimal Exact = 1.00m;
    public const decimal Loose = 0.90m;
    public const decimal OtherLine = 0.80m;

    public static AiGrounded? Find(string? value, string? sourceId, IReadOnlyList<AiTextEntry> entries)
    {
        var wanted = (value ?? string.Empty).Trim();
        if (wanted.Length == 0) return null;

        var cited = sourceId is null ? null : entries.FirstOrDefault(e => string.Equals(e.Id, sourceId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (cited is not null)
        {
            var at = cited.Text.IndexOf(wanted, StringComparison.Ordinal);
            if (at >= 0) return new AiGrounded(wanted, Exact, cited, BoxOf(cited, at, wanted.Length));
            if (LooseFind(cited.Text, wanted) is { } loose)
            {
                var text = cited.Text.Substring(loose.Start, loose.Length);
                return new AiGrounded(text, Loose, cited, BoxOf(cited, loose.Start, loose.Length));
            }
        }

        foreach (var entry in entries)
        {
            if (ReferenceEquals(entry, cited) || (cited is not null && entry.PageNumber != cited.PageNumber)) continue;
            var at = entry.Text.IndexOf(wanted, StringComparison.Ordinal);
            if (at >= 0) return new AiGrounded(wanted, OtherLine, entry, BoxOf(entry, at, wanted.Length));
        }

        return null;
    }

    /// <summary>Where <paramref name="value"/> is in <paramref name="text"/> when only letters and digits are compared, ignoring case.</summary>
    public static (int Start, int Length)? LooseFind(string text, string value)
    {
        var (key, map) = Key(text);
        var (wanted, _) = Key(value);
        if (wanted.Length == 0) return null;
        var at = key.IndexOf(wanted, StringComparison.Ordinal);
        if (at < 0) return null;
        var start = map[at];
        var end = map[at + wanted.Length - 1] + 1;
        return (start, end - start);
    }

    private static (string Key, int[] Map) Key(string text)
    {
        var chars = new List<char>(text.Length);
        var map = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsLetterOrDigit(text[i])) continue;
            chars.Add(char.ToLowerInvariant(text[i]));
            map.Add(i);
        }

        return (new string(chars.ToArray()), map.ToArray());
    }

    /// <summary>The union of the words that overlap the matched characters; the entry's box when it has no word boxes.</summary>
    public static AiBox? BoxOf(AiTextEntry entry, int start, int length)
    {
        var end = start + length;
        var words = entry.Words.Where(w => w.Start < end && w.Start + w.Length > start).Select(w => w.Box).ToList();
        return words.Count > 0 ? AiBox.Union(words) : entry.Box;
    }
}

/// <summary>
/// Checks on an LLM value after grounding (requirements FR-4). Format rules are not repeated here: the schema's validation rules run on every
/// field, whatever filled it. Arithmetic is always done here, never trusted from the LLM. Pure.
/// </summary>
public static class AiFieldChecks
{
    private const decimal Rounding = 1m;

    /// <summary>The value reads as the field's type: a date, a number, a whole number, yes/no; any non-empty text for text fields.</summary>
    public static bool FitsType(string value, FieldDataType type)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return type switch
        {
            FieldDataType.Integer => ValidationRuleEngine.TryNumber(value, out var n) && n == decimal.Truncate(n),
            FieldDataType.String or FieldDataType.Object or FieldDataType.Table => true,
            _ => BestValue.ParsesAs(value, type),
        };
    }

    /// <summary>An amount field whose name, display name or aliases say it is a total.</summary>
    public static bool IsTotal(FieldDefinition field)
    {
        if (field.DataType is not (FieldDataType.Number or FieldDataType.Decimal)) return false;
        var words = string.Join(' ', new[] { field.Name, field.DisplayName }.Concat(field.Hints)).ToLowerInvariant();
        return words.Contains("total") || words.Contains("grand") || words.Contains("amount due") || words.Contains("amountdue") || words.Contains("payable");
    }

    /// <summary>
    /// For a total: true when it equals the sum of a numeric table column (the cell holding the total itself left out), or that sum plus tax
    /// or minus discount found in <paramref name="otherFields"/>, within 1 for rounding. False when tables have numeric columns but none fits.
    /// Null when the check does not apply (not a total, the value is not a number, or no column has two or more numbers).
    /// </summary>
    public static bool? TotalMatches(FieldDefinition field, string value, NormalizedExtractionResult? normalized, IEnumerable<ExtractedField> otherFields)
    {
        if (!IsTotal(field) || !ValidationRuleEngine.TryNumber(value, out var total)) return null;
        var sums = ColumnSums(normalized, total).ToList();
        if (sums.Count == 0) return null;

        var others = otherFields.ToList();
        var tax = Amount(others, "tax", "gst", "vat");
        var discount = Amount(others, "discount");
        var adjusted = sums.SelectMany(s => new[] { s, s + tax, s - discount, s + tax - discount });
        return adjusted.Any(s => Math.Abs(s - total) <= Rounding);
    }

    private static IEnumerable<decimal> ColumnSums(NormalizedExtractionResult? normalized, decimal total)
    {
        foreach (var table in normalized?.Tables ?? [])
        {
            foreach (var column in table.Rows.SelectMany(r => r.Cells).GroupBy(c => c.ColumnIndex))
            {
                var numbers = column.Select(c => ValidationRuleEngine.TryNumber(c.Text ?? string.Empty, out var n) ? (decimal?)n : null)
                    .Where(n => n is not null).Select(n => n!.Value).ToList();
                // The total itself is often the last cell of its column: leave it out of the sum.
                if (numbers.Count > 0 && numbers[^1] == total) numbers.RemoveAt(numbers.Count - 1);
                if (numbers.Count >= 2) yield return numbers.Sum();
            }
        }
    }

    private static decimal Amount(IReadOnlyList<ExtractedField> fields, params string[] words)
    {
        var sum = 0m;
        foreach (var f in fields)
        {
            var name = (f.Name ?? string.Empty).ToLowerInvariant();
            if (words.Any(name.Contains) && ValidationRuleEngine.TryNumber(f.Value ?? string.Empty, out var n)) sum += n;
        }

        return sum;
    }
}
