using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Ai;

/// <summary>A value the LLM returned, found in the document: the document's own text, how well it matched, and where it is.</summary>
public sealed record AiGrounded(string Value, decimal Score, AiTextEntry Entry, AiBox? Box)
{
    /// <summary>Where the value starts in the text of <see cref="Entry"/>.</summary>
    public int Start { get; init; }

    /// <summary>For a value on several lines: the last line, and where the value ends in it.</summary>
    public AiTextEntry? Last { get; init; }

    public int? End { get; init; }
}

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

    /// <summary>
    /// Finds <paramref name="value"/> as a whole token (no letter or digit right before or after it). <paramref name="used"/> holds the places
    /// already taken by other cells of the same table: a repeated value takes the next free place, so two cells never share a box.
    /// </summary>
    public static AiGrounded? Find(string? value, string? sourceId, IReadOnlyList<AiTextEntry> entries, ISet<(string Id, int Start)>? used = null) =>
        FindFree(value, sourceId, entries, used) ?? (used is { Count: > 0 } ? FindFree(value, sourceId, entries, null) : null);

    private static AiGrounded? FindFree(string? value, string? sourceId, IReadOnlyList<AiTextEntry> entries, ISet<(string Id, int Start)>? used)
    {
        var wanted = (value ?? string.Empty).Trim();
        if (wanted.Length == 0) return null;

        var cited = Cited(sourceId, entries);
        // An ID given back as "[L12]" tells the place, but the score stays the lower one, so a person still checks the value.
        var top = IsBare(sourceId) ? Exact : OtherLine;
        if (cited is not null)
        {
            var at = IndexOfToken(cited, wanted, used);
            if (at >= 0)
            {
                used?.Add((cited.Id, at));
                return new AiGrounded(wanted, top, cited, BoxOf(cited, at, wanted.Length)) { Start = at };
            }

            if (LooseFind(cited.Text, wanted) is { } loose)
            {
                var text = cited.Text.Substring(loose.Start, loose.Length);
                return new AiGrounded(text, Math.Min(Loose, top), cited, BoxOf(cited, loose.Start, loose.Length)) { Start = loose.Start };
            }
        }

        foreach (var entry in entries)
        {
            if (ReferenceEquals(entry, cited) || (cited is not null && entry.PageNumber != cited.PageNumber)) continue;
            var at = IndexOfToken(entry, wanted, used);
            if (at < 0) continue;
            used?.Add((entry.Id, at));
            return new AiGrounded(wanted, OtherLine, entry, BoxOf(entry, at, wanted.Length)) { Start = at };
        }

        return null;
    }

    internal static bool IsBare(string? sourceId) => sourceId?.TrimStart().StartsWith('[') != true;

    /// <summary>The line or cell the AI named. It is shown as <c>[L12]</c>, so an ID given back with its brackets is the same ID.</summary>
    internal static AiTextEntry? Cited(string? sourceId, IReadOnlyList<AiTextEntry> entries)
    {
        var id = sourceId?.Trim().TrimStart('[').TrimEnd(']').Trim();
        return string.IsNullOrEmpty(id) ? null : entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static int IndexOfToken(AiTextEntry entry, string wanted, ISet<(string Id, int Start)>? used)
    {
        var text = entry.Text;
        for (var at = text.IndexOf(wanted, StringComparison.Ordinal); at >= 0; at = text.IndexOf(wanted, at + 1, StringComparison.Ordinal))
        {
            var before = at > 0 && char.IsLetterOrDigit(text[at - 1]) && char.IsLetterOrDigit(wanted[0]);
            var end = at + wanted.Length;
            var after = end < text.Length && char.IsLetterOrDigit(text[end]) && char.IsLetterOrDigit(wanted[^1]);
            if (!before && !after && used?.Contains((entry.Id, at)) != true) return at;
        }

        return -1;
    }

    /// <summary>Where <paramref name="value"/> is in <paramref name="text"/> when only letters and digits are compared, ignoring case.</summary>
    public static (int Start, int Length)? LooseFind(string text, string value)
    {
        var (key, map) = Key(text);
        var (wanted, _) = Key(value);
        if (wanted.Length == 0) return null;
        for (var at = key.IndexOf(wanted, StringComparison.Ordinal); at >= 0; at = key.IndexOf(wanted, at + 1, StringComparison.Ordinal))
        {
            // Whole tokens only: the match must not begin or end inside a longer run of letters and digits.
            var startsToken = at == 0 || map[at - 1] != map[at] - 1;
            var last = at + wanted.Length - 1;
            var endsToken = last == map.Length - 1 || map[last + 1] != map[last] + 1;
            if (!startsToken || !endsToken) continue;
            var start = map[at];
            var end = map[last] + 1;
            return (start, end - start);
        }

        return null;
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
