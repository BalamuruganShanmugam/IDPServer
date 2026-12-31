using System.Text.RegularExpressions;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Reads a line-item table that the extractor returned as plain text lines instead of a <c>Table</c> object. This happens on scanned
/// images: the whole page can come back as one block of lines, so "Description Qty Unit Price Amount" followed by
/// "Cloud Server Hosting (12 months) 12 $500.00 $6,000.00" is text, not cells.
/// <para>
/// A table is a header line (2 to 8 words, letters only, no colon) followed by one or more rows that end in the same number (at least two) of numeric values
/// (quantities, prices, amounts; a unit written after a quantity, "4 ea", counts as a value). Each row's leading text is its first column; the numbers fill the remaining columns right to left.
/// The rows stop at the first line that is not such a row, or at a footer line (subtotal, tax, total, ...). The header is split into exactly as
/// many column labels as the rows have values; two-word headers such as "Unit Price" or "Item Code" are kept together. Pure.
/// </para>
/// <para>
/// Receipts also print items without a header, with the quantity marked by an x: "Burger x2 25.00" or "2 x Flat white 7.60". Two or more such
/// lines in a row are a table of Description, Quantity and Amount. The amount is the one printed; whether it is per piece is not decided here.
/// </para>
/// </summary>
internal static class TextTableReader
{
    /// <summary>One table: its column labels, and its rows (one value per label, in label order) with the index of the line each row came from.</summary>
    public sealed record TextTable(IReadOnlyList<string> Columns, IReadOnlyList<(int Line, IReadOnlyList<string> Cells)> Rows);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static readonly Regex Numeric = new(
        @"^\(?[-+]?(?:[$€£₹¥]|USD|EUR|GBP|INR)?\s?[-+]?\d[\d,]*(?:\.\d+)?%?\)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

    /// <summary>A unit of measure written after a quantity: a short lowercase word ("ea", "pcs", "hrs", "kg", "dr").</summary>
    private static readonly Regex UnitWord = new(@"^[a-z]{1,4}\.?$", RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex ItemNumber = new(@"^\d{1,4}$", RegexOptions.CultureInvariant, Timeout);

    private const string PrintedAmount = @"(?<amount>[$€£₹¥]?\s?\d[\d,]*\.\d{2})";

    private static readonly Regex ItemThenQuantity = new(@"^(?<item>\p{L}.*?[^\d\s])\s+[xX×]\s?(?<quantity>\d{1,3})\s+" + PrintedAmount + "$", RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex QuantityThenItem = new(@"^(?<quantity>\d{1,3})\s?[xX×]\s+(?<item>\p{L}.*?\S)\s+" + PrintedAmount + "$", RegexOptions.CultureInvariant, Timeout);

    private static readonly string[] QuantityColumns = ["Description", "Quantity", "Amount"];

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
                var marked = lines.Skip(i).Select(ParseQuantityLine).TakeWhile(cells => cells is not null).Select((cells, offset) => (Line: i + offset, Cells: cells!)).ToList();
                if (marked.Count >= 2)
                {
                    tables.Add(new TextTable(QuantityColumns, marked));
                }

                i += Math.Max(marked.Count, 1);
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

            if (rows.Count == 0)
            {
                // A two-column list ("ITEM  AMOUNT" over "NOODLES  11.98", a receipt) has one number per row. One number alone is a weak signal, so it
                // counts only as three or more rows in a row, after the rule line (-----) that receipts print under the header.
                j = i + 1;
                for (; j < lines.Count; j++)
                {
                    if (rows.Count == 0 && IsRule(lines[j]))
                    {
                        continue;
                    }

                    if (ParseRow(lines[j], allowSingle: true) is not { } single)
                    {
                        break;
                    }

                    rows.Add((j, single.Lead, single.Numbers));
                }

                if (rows.Count < 3)
                {
                    rows.Clear();
                }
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

    /// <summary>"Burger x2 25.00" or "2 x Flat white 7.60": the item, its quantity and the amount; null for any other line.</summary>
    private static IReadOnlyList<string>? ParseQuantityLine(string line)
    {
        var text = line.Trim();
        if (text.Contains(':') || LayoutTableReader.FooterLabel.IsMatch(text)) return null;
        var match = ItemThenQuantity.Match(text);
        if (!match.Success) match = QuantityThenItem.Match(text);
        return match.Success ? [match.Groups["item"].Value, match.Groups["quantity"].Value, match.Groups["amount"].Value] : null;
    }

    private static TextTable? Build(string headerLine, List<(int Line, string Lead, List<string> Numbers)> rows)
    {
        // The value count shared by most rows; rows with another count (a wrapped description, a stray line) are left out.
        var valueCount = rows.GroupBy(r => r.Numbers.Count).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
        var kept = rows.Where(r => r.Numbers.Count == valueCount).ToList();
        var hasLead = kept.Any(r => r.Lead.Length > 0);
        var columnCount = valueCount + (hasLead ? 1 : 0);
        var headerWords = Words(headerLine);

        // One header word per column, with the item number as its own column: "ITEM DESCRIPTION QTY UNIT PRICE TOTAL" over
        // "1 Dell PowerEdge R760 Server 4 ea $4,200.00 $16,800.00". Used only when the header has exactly one word more than the columns
        // found, every row starts with a short token followed by text, and at least half of those tokens are numbers. OCR misreads some item
        // numbers ("fiL" for 1, "3]" for 3): such a token keeps its digits, or else takes the number its neighbours give it.
        var leads = kept.Select(r => Words(r.Lead)).ToList();
        if (hasLead && headerWords.Count == columnCount + 1 && leads.All(w => w.Count > 1 && w[0].Length <= 3)
            && leads.Count(w => ItemNumber.IsMatch(w[0])) * 2 >= leads.Count)
        {
            var numbers = leads.Select(w => ItemNumber.IsMatch(w[0]) ? int.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture) : (int?)null).ToList();
            var numbered = kept.Select((r, i) =>
            {
                var w = leads[i];
                IReadOnlyList<string> cells = [ItemToken(w[0], numbers, i), string.Join(' ', w.Skip(1)), .. r.Numbers];
                return (r.Line, Cells: cells);
            }).ToList();
            return new TextTable(headerWords, numbered);
        }

        var columns = SplitHeader(headerWords, columnCount);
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

    /// <summary>An item number as read, its digits when OCR added marks ("3]"), or the number its neighbours imply ("fiL" before "2").</summary>
    private static string ItemToken(string token, IReadOnlyList<int?> numbers, int index)
    {
        if (numbers[index] is { } number)
        {
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var digits = new string(token.Where(char.IsDigit).ToArray());
        if (digits.Length > 0)
        {
            return digits;
        }

        if (index > 0 && numbers[index - 1] is { } before)
        {
            return (before + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (index + 1 < numbers.Count && numbers[index + 1] is { } after && after > 1)
        {
            return (after - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return token;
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
    private static bool IsRule(string line) => line.Trim().Length >= 3 && line.Trim().All(c => c is '-' or '=' or '_' or '*' or '.');

    private static (string Lead, List<string> Numbers)? ParseRow(string line, bool allowSingle = false)
    {
        if (line.Contains(':') || LayoutTableReader.FooterLabel.IsMatch(line))
        {
            return null;
        }

        var words = Words(line);
        var numbers = new List<string>();
        var k = words.Count - 1;
        while (k >= 0)
        {
            // A unit after a quantity ("4 ea $4,200.00") is its own column, between numbers already read and a number before it.
            var isUnit = UnitWord.IsMatch(words[k]) && k > 0 && Numeric.IsMatch(words[k - 1]) && numbers.Any(n => Numeric.IsMatch(n));
            if (!Numeric.IsMatch(words[k]) && !isUnit)
            {
                break;
            }

            numbers.Insert(0, words[k]);
            k--;
        }

        // One number is too weak a signal (an address ending in a zip code, a reference): a row needs at least two values (quantity, price, amount).
        if (numbers.Count(n => Numeric.IsMatch(n)) < (allowSingle ? 1 : 2) || (allowSingle && k < 0))
        {
            return null;
        }

        return (string.Join(' ', words.Take(k + 1)), numbers);
    }

    /// <summary>
    /// Splits header words into exactly <paramref name="count"/> labels. Adjacent words are joined where they read as one label ("Unit Price"),
    /// best pairs first; any words still left over are joined into the first label ("Item Description").
    /// </summary>
    internal static IReadOnlyList<string>? SplitHeader(IReadOnlyList<string> words, int count, bool onlyWhenClear = false)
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

            if (best < 0 && onlyWhenClear)
            {
                return null;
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
