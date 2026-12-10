using System.Text.RegularExpressions;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Reads a line-item table that the extractor returned as plain text lines instead of a <c>Table</c> object. This happens on scanned
/// images: the whole page can come back as one block of lines, so "Description Qty Unit Price Amount" followed by
/// "Cloud Server Hosting (12 months) 12 $500.00 $6,000.00" is text, not cells.
/// <para>
/// A table is a header line (2 to 8 words, letters only, no colon) followed by one or more rows that end in the same number (at least two) of numeric values
/// (quantities, prices, amounts). Each row's leading text is its first column; the numbers fill the remaining columns right to left.
/// The rows stop at the first line that is not such a row, or at a footer line (subtotal, tax, total, ...). The header is split into exactly as
/// many column labels as the rows have values; two-word headers such as "Unit Price" or "Item Code" are kept together. Pure.
/// </para>
/// </summary>
internal static class TextTableReader
{
    /// <summary>One table: its column labels, and its rows (one value per label, in label order) with the index of the line each row came from.</summary>
    public sealed record TextTable(IReadOnlyList<string> Columns, IReadOnlyList<(int Line, IReadOnlyList<string> Cells)> Rows);

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    private static readonly Regex Numeric = new(
        @"^\(?[-+]?(?:[$€£₹¥]|USD|EUR|GBP|INR)?\s?[-+]?\d[\d,]*(?:\.\d+)?%?\)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex HeaderWord = new(@"^[\p{L}][\p{L}.#/&()%-]*$|^#$", RegexOptions.CultureInvariant, Timeout);

    /// <summary>First words of two-word column labels ("Unit Price", "Line Total", "Item Code").</summary>
    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "unit", "line", "item", "total", "tax", "part", "product", "list", "net", "gross", "extended", "ext", "ext.", "sales", "hsn", "sac", "sku",
        "po", "vat", "gst", "discount", "service", "hourly", "base",
    };

    /// <summary>Second words of two-word column labels.</summary>
    private static readonly HashSet<string> HeadNouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "price", "cost", "total", "amount", "number", "no", "no.", "#", "code", "rate", "date", "description", "name", "value", "qty", "quantity",
    };

    public static IReadOnlyList<TextTable> Read(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var tables = new List<TextTable>();
        var i = 0;
        while (i < lines.Count)
        {
            if (!IsHeader(lines[i]))
            {
                i++;
                continue;
            }

            var rows = new List<(int Line, string Lead, List<string> Numbers)>();
            var j = i + 1;
            for (; j < lines.Count; j++)
            {
                if (ParseRow(lines[j]) is not { } row)
                {
                    break;
                }

                rows.Add((j, row.Lead, row.Numbers));
            }

            var table = rows.Count > 0 ? Build(lines[i], rows) : null;
            if (table is not null)
            {
                tables.Add(table);
                i = j;
            }
            else
            {
                i++;
            }
        }

        return tables;
    }

    private static TextTable? Build(string headerLine, List<(int Line, string Lead, List<string> Numbers)> rows)
    {
        // The value count shared by most rows; rows with another count (a wrapped description, a stray line) are left out.
        var valueCount = rows.GroupBy(r => r.Numbers.Count).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
        var kept = rows.Where(r => r.Numbers.Count == valueCount).ToList();
        var hasLead = kept.Any(r => r.Lead.Length > 0);
        var columnCount = valueCount + (hasLead ? 1 : 0);
        var columns = SplitHeader(Words(headerLine), columnCount);
        if (columns is null)
        {
            return null;
        }

        var cells = new List<(int Line, IReadOnlyList<string> Cells)>();
        foreach (var row in kept)
        {
            var values = new List<string>();
            if (hasLead)
            {
                values.Add(row.Lead);
            }

            values.AddRange(row.Numbers);
            cells.Add((row.Line, values));
        }

        return new TextTable(columns, cells);
    }

    /// <summary>True when line <paramref name="index"/> is a table header followed by a row: the start of an item table.</summary>
    public static bool StartsTable(IReadOnlyList<string> lines, int index) =>
        index >= 0 && index + 1 < lines.Count && IsHeader(lines[index]) && ParseRow(lines[index + 1]) is not null;

    private static bool IsHeader(string line)
    {
        if (line.Contains(':') || LayoutTableReader.FooterLabel.IsMatch(line))
        {
            return false;
        }

        var words = Words(line);
        return words.Count is >= 2 and <= 8 && words.All(w => HeaderWord.IsMatch(w));
    }

    /// <summary>A row: leading text, then at least one numeric value at the end. Lines with a colon or footer lines are not rows.</summary>
    private static (string Lead, List<string> Numbers)? ParseRow(string line)
    {
        if (line.Contains(':') || LayoutTableReader.FooterLabel.IsMatch(line))
        {
            return null;
        }

        var words = Words(line);
        var numbers = new List<string>();
        var k = words.Count - 1;
        while (k >= 0 && Numeric.IsMatch(words[k]))
        {
            numbers.Insert(0, words[k]);
            k--;
        }

        // One number is too weak a signal (an address ending in a zip code, a reference): a row needs at least two values (quantity, price, amount).
        if (numbers.Count < 2)
        {
            return null;
        }

        return (string.Join(' ', words.Take(k + 1)), numbers);
    }

    /// <summary>
    /// Splits header words into exactly <paramref name="count"/> labels. Adjacent words are joined where they read as one label ("Unit Price"),
    /// best pairs first; any words still left over are joined into the first label ("Item Description").
    /// </summary>
    internal static IReadOnlyList<string>? SplitHeader(IReadOnlyList<string> words, int count)
    {
        if (count < 1 || words.Count < count)
        {
            return null;
        }

        var labels = words.Select(w => new List<string> { w }).ToList();
        while (labels.Count > count)
        {
            var best = -1;
            var bestScore = 0;
            for (var i = 0; i + 1 < labels.Count; i++)
            {
                if (labels[i].Count > 1 || labels[i + 1].Count > 1)
                {
                    continue;
                }

                var score = (Modifiers.Contains(labels[i][0]) ? 2 : 0) + (HeadNouns.Contains(labels[i + 1][0]) ? 1 : 0);
                if (score >= 2 && score > bestScore)
                {
                    best = i;
                    bestScore = score;
                }
            }

            if (best < 0)
            {
                // No pair reads as one label: the extra words belong to the first (description) column.
                labels[0].AddRange(labels[1]);
                labels.RemoveAt(1);
                continue;
            }

            labels[best].AddRange(labels[best + 1]);
            labels.RemoveAt(best + 1);
        }

        return labels.Select(l => string.Join(' ', l)).ToList();
    }

    private static List<string> Words(string line) =>
        line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
