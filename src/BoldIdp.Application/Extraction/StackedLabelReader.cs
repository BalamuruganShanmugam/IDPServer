using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Reads labels printed above their values, as on a passport card or ID: "PASSPORT NO." in small type over "C03855219", "SURNAME" over
/// "CARPENTER", in one or more columns. The extractor gives each line as its own text object with no colon. Read as "two objects on one line"
/// (see <c>PairSplitLabels</c>) the left column's label was paired with the right column's label at the same height ("Surname = DATE OF ISSUE",
/// "Nationality = AUTHORITY").
/// <para>
/// A column is a run of objects with the same left edge (within one line height), top to bottom. In it, an object is a label of the object
/// directly below it when:
/// <list type="bullet">
/// <item>the label has a letter, no digit and no colon, and is at most five words;</item>
/// <item>its type is smaller than the value's (height at most 90% of the value's): the mark of a caption, which a heading over body text
/// ("PARTY A (Service Provider)" over "Vertex Consulting LLC") is not;</item>
/// <item>the value starts at most about one line below the label's bottom.</item>
/// </list>
/// A column must give at least two such pairs, so two unrelated lines that happen to sit one above the other are never paired. The objects used
/// are returned so no other reader pairs them again. Pure.
/// </para>
/// </summary>
internal static class StackedLabelReader
{
    private const int MaxLabelWords = 5;
    private const decimal MaxLabelToValueHeight = 0.9m;

    public static List<ExtractedField> Read(
        List<(string Text, decimal[] Bounds, decimal Confidence)> items, int pageNumber, decimal? pageWidth, decimal? pageHeight, string source,
        Func<string, string, (string Name, string Value)?> tryPair, out HashSet<decimal[]> used)
    {
        used = new HashSet<decimal[]>(ReferenceEqualityComparer.Instance);
        var result = new List<ExtractedField>();
        var remaining = items.Where(i => i.Bounds.Length >= 4 && i.Bounds[3] > 0).OrderBy(i => i.Bounds[0]).ToList();
        while (remaining.Count > 0)
        {
            var first = remaining[0];
            var column = remaining.Where(i => Math.Abs(i.Bounds[0] - first.Bounds[0]) <= Math.Max(i.Bounds[3], first.Bounds[3]))
                .OrderBy(i => i.Bounds[1])
                .ToList();
            remaining.RemoveAll(i => column.Contains(i));

            var pairs = new List<((string Text, decimal[] Bounds, decimal Confidence) Label, (string Text, decimal[] Bounds, decimal Confidence) Value)>();
            for (var k = 0; k + 1 < column.Count;)
            {
                if (IsStackedPair(column[k], column[k + 1]))
                {
                    pairs.Add((column[k], column[k + 1]));
                    k += 2;
                }
                else
                {
                    k++;
                }
            }

            if (pairs.Count < 2)
            {
                continue;
            }

            foreach (var (label, value) in pairs)
            {
                if (tryPair(label.Text, value.Text) is not { } pair)
                {
                    continue;
                }

                used.Add(label.Bounds);
                used.Add(value.Bounds);
                var vb = value.Bounds;
                var location = new LocationMetadata { PageNumber = pageNumber, X = vb[0], Y = vb[1], Width = vb[2], Height = vb[3], PageWidth = pageWidth, PageHeight = pageHeight };
                result.Add(new ExtractedField
                {
                    Name = pair.Name,
                    Value = pair.Value,
                    Confidence = Math.Min(label.Confidence, value.Confidence),
                    PageNumber = pageNumber,
                    Source = source,
                    LocationMetadata = JsonSerializer.Serialize(location)
                });
            }
        }

        return result;
    }

    private static bool IsStackedPair((string Text, decimal[] Bounds, decimal Confidence) label, (string Text, decimal[] Bounds, decimal Confidence) value)
    {
        var text = label.Text.Trim();
        if (!text.Any(char.IsLetter) || text.Any(char.IsDigit) || text.Contains(':')
            || text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxLabelWords)
        {
            return false;
        }

        var labelHeight = label.Bounds[3];
        var valueHeight = value.Bounds[3];
        if (labelHeight > valueHeight * MaxLabelToValueHeight)
        {
            return false;
        }

        var gap = value.Bounds[1] - (label.Bounds[1] + labelHeight);
        return gap >= -labelHeight * 0.5m && gap <= valueHeight * 1.2m;
    }
}
