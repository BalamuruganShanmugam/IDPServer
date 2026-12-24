using System.Text.Json;

namespace BoldIdp.Application.Extraction;

/// <summary>One field read from a layout table: a label, its value, the value cell's bounds (x, y, width, height) when known, and which kind of table shape produced it.</summary>
internal sealed record LayoutTableField(string Name, string Value, decimal[]? Rect, string Shape, decimal[]? LabelRect = null, decimal[]? ValueRect = null);

/// <summary>
/// Reads fields out of a Syncfusion layout <c>Table</c> object (IDP-EX-005). Verified against real Smart Data Extractor output: key/value forms
/// (claim, application, PO header, receipt) come back as two-column tables, and line items as grids with a header row. Cell text is in
/// <c>Content.Text</c> (the docs say <c>Content.Value</c>; both are read). Overlapping merged cells repeat the same text at the same position and
/// are treated as one observation. Order is by row, then column, so the same payload always gives the same fields.
/// </summary>
internal static class LayoutTableReader
{
    public const string KeyValueShape = "KeyValue";
    public const string GridShape = "Grid";

    private sealed record Cell(int Row, int Col, int ColSpan, string[] Lines, decimal[]? Rect)
    {
        public bool IsSingleLine => Lines.Length == 1;

        public string Text => string.Join(' ', Lines);
    }

    public static IReadOnlyList<LayoutTableField> Read(JsonElement table, Func<string, string, (string Name, string Value)?> tryPair, Func<string, string> normalizeLabel, Func<decimal[], string[]>? recover = null)
    {
        var cells = ReadCells(table, recover);
        var result = new List<LayoutTableField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string name, string value, decimal[]? rect, string shape, decimal[]? labelRect = null, decimal[]? valueRect = null)
        {
            if (!seen.Add(name.ToLowerInvariant() + "\u0001" + value) && shape == KeyValueShape)
            {
                return;
            }

            result.Add(new LayoutTableField(name, value, rect, shape, labelRect, valueRect));
        }

        // Pass 1: "Label: value" lines inside any cell (single or aggregated multi-line cells). A cell just right of a "Label:" cell is that
        // label's value and is left to pass 2, even when it holds a colon itself: on a contract the value cell "NDA-2024-7756 Effective Date:
        // 11/15/2024" was read as a field named "Nda-2024-7756 effective date" and "Contract No:" lost its value. The value is split later.
        var valueCells = cells.GroupBy(c => c.Row)
            .SelectMany(g =>
            {
                var row = KeepDistinct(g.OrderBy(c => c.Col).ToList());
                return row.Where((c, i) => i > 0 && row[i - 1].IsSingleLine && row[i - 1].Lines[0].TrimEnd().EndsWith(':')
                    && !RepeatsLabelEnd(row[i - 1], c, tryPair));
            })
            .ToHashSet();
        var consumed = new HashSet<Cell>();
        foreach (var cell in cells.Where(c => !valueCells.Contains(c)))
        {
            foreach (var line in cell.Lines)
            {
                if (tryPair(line, string.Empty) is { } pair)
                {
                    consumed.Add(cell);
                    var (name, rect) = CompleteLabel(cells, cell, pair, consumed, tryPair);
                    Add(name, pair.Value, rect, KeyValueShape);
                }
            }
        }

        // A label whose row has nothing to its right can have its value in a taller cell that starts on the row above and reaches down beside
        // it ("PO Number:" on the last row of an address block, its value "PO-7741-A" in a cell spanning that row and the one above).
        foreach (var label in cells.Where(c => !consumed.Contains(c) && c.IsSingleLine && IsLabelCell(c) && c.Rect is not null).ToList())
        {
            var l = label.Rect!;
            if (cells.Any(c => c != label && !consumed.Contains(c) && c.Row == label.Row && c.Col > label.Col))
            {
                continue;
            }

            var value = cells
                .Where(c => !consumed.Contains(c) && c.Row < label.Row && c.Col > label.Col && !IsLabelCell(c) && c.Rect is { } v
                    && v[0] >= l[0] + l[2] - 5m && v[1] <= l[1] + (l[3] / 2) && l[1] + (l[3] / 2) <= v[1] + v[3])
                .OrderBy(c => c.Rect![0])
                .FirstOrDefault();
            if (value is not null && tryPair(StripColon(label.Lines[0]), value.Text) is { } spanPair)
            {
                consumed.Add(label);
                consumed.Add(value);
                Add(spanPair.Name, spanPair.Value, Union([label.Rect, value.Rect]), KeyValueShape, label.Rect, value.Rect);
            }
        }

        // Pass 2: one kept cell per position, rows in order, cells in column order.
        var rows = cells.Where(c => !consumed.Contains(c))
            .GroupBy(c => c.Row)
            .OrderBy(g => g.Key)
            .Select(g => KeepDistinct(DropCombined(g.ToList()).OrderBy(c => c.Col).ToList()))
            .Where(r => r.Count > 0)
            .ToList();

        var plainRows = new List<List<Cell>>();
        foreach (var row in rows)
        {
            var rest = new List<Cell>();
            for (var i = 0; i < row.Count; i++)
            {
                var label = row[i];
                if (IsLabelCell(label) && i + 1 < row.Count)
                {
                    var value = row[i + 1];
                    // A label is never the value of the label before it ("Lease No:" followed by "Date:"): it starts its own pair.
                    if (IsLabelCell(value))
                    {
                        rest.Add(label);
                        continue;
                    }

                    if (tryPair(StripColon(label.Lines[0]), value.Text) is { } pair)
                    {
                        // The highlight covers the label and the value (a label cell holding spill-over lines is left out of the box).
                        Add(pair.Name, pair.Value, label.IsSingleLine ? Union([label.Rect, value.Rect]) : value.Rect, KeyValueShape, label.IsSingleLine ? label.Rect : null, value.Rect);
                    }

                    i++;
                    continue;
                }

                rest.Add(label);
            }

            if (rest.Count > 0)
            {
                plainRows.Add(rest);
            }
        }

        // A one-column block under a heading ("BILL TO" / "Acme Corporation" / "456 Business Blvd" / ...) is one field: the heading is the label
        // and the lines below it, joined, are the value (up to four lines, as for a bare label in text; see LabelColumnReader).
        if (plainRows.Count >= 2 && plainRows.All(r => r.Count == 1) && IsHeading(plainRows[0][0]))
        {
            var below = ValueLinesBelow(plainRows[0][0], plainRows.Skip(1).Select(r => r[0]));
            if (below.Count == 0)
            {
                return result;
            }

            var value = string.Join(", ", below.Select(c => c.Text.Trim()).Where(t => t.Length > 0));
            if (tryPair(normalizeLabel(StripColon(plainRows[0][0].Lines[0])), value) is { } block)
            {
                Add(block.Name, block.Value, Union(below.Select(c => c.Rect)), KeyValueShape);
            }

            return result;
        }

        var columns = plainRows.SelectMany(r => r.Select(c => c.Col)).Distinct().Count();
        // A form laid out as a table ("Bank Name | Northstar Bank | Currency | INR" over "Account Number | 4589... | Account Name | ...", with
        // "Statement Period | 01 Nov - 30 Nov" rows of two cells between) has no header row: its first row is label, value, label, value.
        // Read as a grid, each value came back under the label above it ("Bank Name" = "Account Number").
        // A value that wraps over two cells ("24 Lake View Road, Chennai," | "Tamil Nadu 600042") makes a row of a label and two cells.
        var pairRows = plainRows.Count(r => (r.Count == 2 || (r.Count == 3 && !r[0].Text.Any(char.IsDigit))) && HasLetter(r[0].Text) && !FooterLabel.IsMatch(r[0].Text));
        var keyValueGrid = columns >= 4 && pairRows >= 2 && pairRows * 3 >= plainRows.Count && plainRows.Any(r => r.Count >= 4 && r.Count % 2 == 0);
        var headerIndex = columns >= 3 && !keyValueGrid ? plainRows.FindIndex(r => r.Count >= 3 && r.All(c => HasLetter(c.Text))) : -1;
        if (headerIndex >= 0)
        {
            var header = SplitJoinedHeadings(plainRows[headerIndex], plainRows.Skip(headerIndex + 1).ToList());
            // The engine can size a table past its items (insurance_claim_02: it ran on through "Total Claimed:", "NET PAYABLE" and the next
            // section's "Adjuster ID:", and those cells landed in the item columns). A "Total:"-style label with a colon ends the items.
            var itemsEnd = cells.Where(c => c.Row > header[0].Row && c.IsSingleLine && c.Text.Trim().EndsWith(':') && FooterLabel.IsMatch(c.Text))
                .Select(c => c.Row).DefaultIfEmpty(int.MaxValue).Min();
            foreach (var row in plainRows.Skip(headerIndex + 1))
            {
                if (row.Min(c => c.Row) >= itemsEnd)
                {
                    break;
                }

                // Footer rows (subtotal, tax, total) are not line items.
                // A row with a cell under every header is a line item even when its description starts like a footer ("Freight Forwarding").
                if (FooterLabel.IsMatch(row[0].Text) && (row.Count < header.Count || row[0].Text.TrimEnd().EndsWith(':')))
                {
                    continue;
                }

                var aligned = SplitMergedCells(header, AlignToHeader(header, row));
                if (!aligned.Any(a => !string.IsNullOrWhiteSpace(a.Text)))
                {
                    continue;
                }

                foreach (var (head, text, rect) in aligned)
                {
                    if (tryPair(normalizeLabel(head.Text), text) is { } pair)
                    {
                        Add(pair.Name, pair.Value, rect, GridShape);
                    }
                    else if (string.IsNullOrWhiteSpace(text))
                    {
                        var label = normalizeLabel(head.Text);
                        if (!string.IsNullOrWhiteSpace(label))
                        {
                            Add(label, string.Empty, rect, GridShape);
                        }
                    }
                    else if (head.Text.Trim() is { Length: 1 } letter && char.IsLetter(letter[0]) && tryPair("Column", text) is { } cut)
                    {
                        // A header cut to one letter ("L" for "TOTAL" on a dark band) keeps its column; the name is completed from OCR later.
                        Add(letter.ToUpperInvariant(), cut.Value, rect, GridShape);
                    }
                }

            }

            return result;
        }

        foreach (var row in plainRows.Where(r => r.Count == 2 || (keyValueGrid && ((r.Count >= 4 && r.Count % 2 == 0) || (r.Count == 3 && !r[0].Text.Any(char.IsDigit))))))
        {
            if (row.Count == 3)
            {
                if (HasLetter(row[0].Text) && tryPair(normalizeLabel(row[0].Text), row[1].Text + " " + row[2].Text) is { } wrapped)
                {
                    Add(wrapped.Name, wrapped.Value, Union([row[0].Rect, row[1].Rect, row[2].Rect]), KeyValueShape, row[0].Rect, Union([row[1].Rect, row[2].Rect]));
                }

                continue;
            }

            for (var i = 0; i + 1 < row.Count; i += 2)
            {
                if (HasLetter(row[i].Text) && tryPair(normalizeLabel(row[i].Text), row[i + 1].Text) is { } pair)
                {
                    Add(pair.Name, pair.Value, Union([row[i].Rect, row[i + 1].Rect]), KeyValueShape, row[i].Rect, row[i + 1].Rect);
                }
            }
        }

        return result;
    }

    /// <summary>Footer lines of an item table (subtotal, tax, total, ...). Also used by <see cref="TextTableReader"/>.</summary>
    internal static readonly System.Text.RegularExpressions.Regex FooterLabel = new(
        @"^\s*(sub\s*-?\s*total|grand\s+total|total(\s+(due|amount|tax))?|(sales\s+)?tax|vat|gst|balance(\s+due)?|amount\s+due|discount|shipping|freight)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// The engine can join the headings of neighbouring columns into one cell while the values below stay apart: a bank statement came back
    /// with "Amount Balance" over a column of amounts and a column of balances, a purchase order with "Unit Price Amount". The joined label
    /// matches no schema column, so both columns stayed empty. A heading of several words is split when most rows below it have the same
    /// number (two or more) of separate cells with one number each inside its box, and its words divide clearly over that many columns
    /// ("Unit Price" stays together). Otherwise it is kept as it is: a wrong heading would put values in the wrong field.
    /// </summary>
    private static List<Cell> SplitJoinedHeadings(List<Cell> header, List<List<Cell>> rows)
    {
        var result = new List<Cell>();
        foreach (var heading in header)
        {
            var words = heading.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (heading.Rect is not { } h || words.Length < 2)
            {
                result.Add(heading);
                continue;
            }

            var under = rows
                .Select(r => r.Where(c => c.Rect is { } b && b[0] + (b[2] / 2) >= h[0] && b[0] + (b[2] / 2) <= h[0] + h[2]).OrderBy(c => c.Rect![0]).ToList())
                .Where(r => r.Count > 0)
                .ToList();
            var separate = under
                .Where(r => r.Count >= 2 && r.All(c => NumericToken.IsMatch(c.Text.Replace(" ", string.Empty))))
                .GroupBy(r => r.Count)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();
            if (separate is null || separate.Count() * 2 <= under.Count || TextTableReader.SplitHeader(words, separate.Key, onlyWhenClear: true) is not { } labels)
            {
                result.Add(heading);
                continue;
            }

            // Each part's box ends halfway between its column and the next one.
            var left = h[0];
            for (var i = 0; i < labels.Count; i++)
            {
                var column = i;
                var right = i == labels.Count - 1
                    ? h[0] + h[2]
                    : separate.Average(r => (r[column].Rect![0] + r[column].Rect![2] + r[column + 1].Rect![0]) / 2);
                result.Add(new Cell(heading.Row, separate.First()[i].Col, 1, [labels[i]], [left, h[1], right - left, h[3]]));
                left = right;
            }
        }

        return result;
    }

    /// <summary>
    /// Pairs each cell of a row with its header. A row with as many cells as the header is read left to right. A shorter or longer row (an empty or merged cell was
    /// dropped) is placed by column number instead of being skipped; a cell with no header above it is left out.
    /// </summary>
    private static IEnumerable<(Cell Head, Cell Cell)> AlignToHeader(List<Cell> header, List<Cell> row)
    {
        if (row.Count == header.Count)
        {
            for (var i = 0; i < row.Count; i++) yield return (header[i], row[i]);
            yield break;
        }

        foreach (var cell in row)
        {
            // Position first: a scan can give a merged cell the column number of its neighbour (insurance_claim_02: "$1,200.00 $1,100.00"
            // came back as column 0, under Item / Damage, though it sits under Claimed and Approved). The header the cell overlaps most is its
            // column; the column number is used only when there are no boxes to compare.
            var head = MostOverlapped(header, cell)
                ?? header.FirstOrDefault(h => h.Col == cell.Col)
                ?? header.FirstOrDefault(h => cell.Col > h.Col && cell.Col < h.Col + Math.Max(1, h.ColSpan));
            if (head is not null) yield return (head, cell);
        }
    }

    /// <summary>The header cell whose horizontal extent overlaps <paramref name="cell"/> the most, or null without boxes or overlap.</summary>
    private static Cell? MostOverlapped(List<Cell> header, Cell cell)
    {
        if (cell.Rect is not { } r) return null;
        Cell? best = null;
        var bestOverlap = 0m;
        foreach (var h in header)
        {
            if (h.Rect is not { } hr) continue;
            var overlap = Math.Min(r[0] + r[2], hr[0] + hr[2]) - Math.Max(r[0], hr[0]);
            if (overlap > bestOverlap)
            {
                best = h;
                bestOverlap = overlap;
            }
        }

        return best;
    }

    private static readonly System.Text.RegularExpressions.Regex NumericToken = new(
        @"^\(?[-+]?(?:[$€£₹¥])?[-+]?\d[\d,]*(?:\.\d+)?%?\)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// A scan can merge neighbouring cells into one: on an insurance claim the first row's Claimed and Approved amounts came back as one cell
    /// "$1,450.00 $1,450.00" whose box covers both columns, with no Approved cell. Left as is, the Approved column was one value short and every
    /// later Approved value moved up a row. A cell whose box covers the centres of two or more header cells is split across them when its text
    /// is one value per column: all numbers, or leading text followed by one number per remaining column. Anything else is kept as one cell.
    /// A header already filled by its own cell in the row keeps that cell. Each split part gets the box of its column within the cell's row.
    /// </summary>
    private static IEnumerable<(Cell Head, string Text, decimal[]? Rect)> SplitMergedCells(List<Cell> header, IEnumerable<(Cell Head, Cell Cell)> aligned)
    {
        var pairs = aligned.ToList();
        var filled = pairs.Select(p => p.Head).ToHashSet();
        var result = new List<(Cell Head, string Text, decimal[]? Rect)>();
        foreach (var (head, cell) in pairs)
        {
            var spanned = cell.Rect is { } r
                ? header.Where(h => h.Rect is { } hr && hr[0] + (hr[2] / 2) >= r[0] && hr[0] + (hr[2] / 2) <= r[0] + r[2]).OrderBy(h => h.Col).ToList()
                : new List<Cell>();
            if (spanned.Count >= 2 && spanned[0] == head && spanned.Skip(1).All(h => !filled.Contains(h)) && SplitAcross(cell.Text, spanned.Count) is { } parts)
            {
                for (var i = 0; i < spanned.Count; i++)
                {
                    var hr = spanned[i].Rect!;
                    result.Add((spanned[i], parts[i], new[] { hr[0], cell.Rect![1], hr[2], cell.Rect[3] }));
                }

                continue;
            }

            result.Add((head, cell.Text, cell.Rect));
        }

        return result;
    }

    /// <summary>Splits merged text into exactly <paramref name="count"/> parts, or null: all numeric tokens, or leading text and count - 1 numbers.</summary>
    private static string[]? SplitAcross(string text, int count)
    {
        var tokens = JoinSigns(text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var trailing = 0;
        while (trailing < tokens.Length && NumericToken.IsMatch(tokens[tokens.Length - 1 - trailing].Replace(" ", string.Empty))) trailing++;

        if (tokens.Length == count && trailing == count) return tokens;
        if (trailing == count - 1 && tokens.Length > trailing)
        {
            var lead = string.Join(' ', tokens.Take(tokens.Length - trailing));
            return [lead, .. tokens.Skip(tokens.Length - trailing)];
        }

        return null;
    }

    /// <summary>A sign written apart from its number ("- 2,200.00", "+ 700.00") stays with it as one token.</summary>
    private static string[] JoinSigns(string[] tokens)
    {
        var joined = new List<string>(tokens.Length);
        for (var i = 0; i < tokens.Length; i++)
        {
            joined.Add(tokens[i] is "+" or "-" && i + 1 < tokens.Length ? $"{tokens[i]} {tokens[++i]}" : tokens[i]);
        }

        return [.. joined];
    }

    private static string StripColon(string label) => label.TrimEnd().TrimEnd(':').Trim();

    /// <summary>
    /// A label cell: one line ending in a colon ("Term:"), or lines that all end in a colon, the first being the cell's label and the rest
    /// spill-over from the rows around it ("Insurance Provider:" over "No.:" from "Policy No.:" below).
    /// </summary>
    /// <summary>
    /// The lines that are the value of a heading: up to four, taken from the rows under it while each one starts where the heading starts, follows
    /// the line before it without a gap of more than one line, and is not itself a label (a line ending in a colon). The block stops at the first
    /// line that fails, so another section under the heading is not read as its value. Without boxes only the colon test applies.
    /// </summary>
    /// <summary>
    /// The lines of a table that is really one column of text (a printed receipt: every row is one full-width cell holding "NOODLES   11.98"),
    /// or null for a real grid. Such a table has no cells to read columns from, so its lines are read as text lines.
    /// </summary>
    public static string[]? TextLines(JsonElement table)
    {
        var cells = ReadCells(table);
        if (cells.Count < 6)
        {
            return null;
        }

        var width = cells.Max(c => c.Col + c.ColSpan);
        var wide = cells.Where(c => c.Col == 0 && c.ColSpan >= width).ToList();
        return width >= 2 && wide.Count * 10 >= cells.Count * 9 ? wide.OrderBy(c => c.Row).SelectMany(c => c.Lines).ToArray() : null;
    }

    private static List<Cell> ValueLinesBelow(Cell heading, IEnumerable<Cell> rowsBelow)
    {
        var lines = new List<Cell>();
        var previous = heading;
        foreach (var cell in rowsBelow)
        {
            if (lines.Count == 4 || cell.Text.TrimEnd().EndsWith(':'))
            {
                break;
            }

            if (previous.Rect is { } p && cell.Rect is { } c && heading.Rect is { } h)
            {
                var gap = c[1] - (p[1] + p[3]);
                if (Math.Abs(c[0] - h[0]) > Math.Max(h[3], 10m) || gap > Math.Max(p[3], c[3]))
                {
                    break;
                }
            }

            lines.Add(cell);
            previous = cell;
        }

        return lines;
    }

    private static bool IsLabelCell(Cell cell) =>
        cell.Lines.Length > 0 && cell.Lines.All(l => l.TrimEnd().EndsWith(':')) && cell.Lines[0].Any(char.IsLetter) && !IsOptionLine(cell.Text);

    /// <summary>A line of check-box options that ends in a value, not a label.</summary>
    private static bool IsOptionLine(string text) => OptionGlyph.Matches(text).Count >= 2;

    private static readonly System.Text.RegularExpressions.Regex OptionGlyph = new(
        @"(?<=\s)(?:[O0]{1,2}|\[)(?=\s\p{L})", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// The full label of a "Label: value" cell. A scan can return a row twice, as whole cells and as pieces: "Lease No:" beside
    /// "No: CLSE-2024-5540", and "Date:" inside "Date: 11/18/2024". A label cell on the same row that starts left of the pair cell, touches or
    /// overlaps it, and whose words end with the pair's label is the full label ("Lease No"); a label cell inside the pair cell with the same
    /// label is a repeat. Both are used up, so neither is paired again with the cell after it. Returns the name and a box covering both.
    /// </summary>
    private static (string Name, decimal[]? Rect) CompleteLabel(List<Cell> cells, Cell cell, (string Name, string Value) pair, HashSet<Cell> consumed, Func<string, string, (string Name, string Value)?> tryPair)
    {
        var name = pair.Name;
        var rect = cell.Rect;
        if (cell.Rect is not { } c)
        {
            return (name, rect);
        }

        foreach (var other in cells)
        {
            if (other == cell || other.Row != cell.Row || !other.IsSingleLine || !IsLabelCell(other) || other.Rect is not { } o)
            {
                continue;
            }

            var otherLabel = StripColon(other.Lines[0]);
            var overlap = Math.Min(o[0] + o[2], c[0] + c[2]) - Math.Max(o[0], c[0]);
            if (o[0] > c[0] + 4m)
            {
                if (overlap > 0 && Key(otherLabel) == Key(name))
                {
                    consumed.Add(other);
                }

                continue;
            }

            if (overlap >= -10m && Key(otherLabel).EndsWith(Key(name), StringComparison.Ordinal) && Key(name).Length > 0)
            {
                consumed.Add(other);
                if (Key(otherLabel).Length > Key(name).Length && tryPair(otherLabel, pair.Value) is { } full)
                {
                    name = full.Name;
                    rect = Union([o, c]);
                }
            }
        }

        return (name, rect);
    }

    /// <summary>
    /// A cell that starts with the end of the label before it, as a "Label: value" pair of its own: "Lease No:" beside "No: CLSE-2024-5540"
    /// (lease_agreement_02). It is the same row returned again in pieces, not the label's value; pass 1 reads it and completes its label
    /// (see <see cref="CompleteLabel"/>).
    /// </summary>
    private static bool RepeatsLabelEnd(Cell label, Cell cell, Func<string, string, (string Name, string Value)?> tryPair)
    {
        if (!cell.IsSingleLine || tryPair(cell.Lines[0], string.Empty) is not { } pair)
        {
            return false;
        }

        var name = Key(pair.Name);
        return name.Length > 0 && Key(StripColon(label.Lines[0])).EndsWith(name, StringComparison.Ordinal);
    }

    private static string Key(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>
    /// A heading cell: one short line of words starting with a capital, no digits, not the end of a sentence ("BILL TO", "Ship To:",
    /// "Remit To"; not "library.").
    /// </summary>
    private static bool IsHeading(Cell cell)
    {
        var text = StripColon(cell.Text);
        return cell.IsSingleLine && text.Length is > 0 and <= 30 && char.IsUpper(text.FirstOrDefault(char.IsLetter)) && !text.Any(char.IsDigit)
            && !text.EndsWith('.') && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4;
    }

    /// <summary>The box covering all the given boxes (x, y, width, height); null when none is known.</summary>
    private static decimal[]? Union(IEnumerable<decimal[]?> rects)
    {
        var known = rects.Where(r => r is { Length: 4 }).Select(r => r!).ToList();
        if (known.Count == 0) return null;
        var left = known.Min(r => r[0]);
        var top = known.Min(r => r[1]);
        var right = known.Max(r => r[0] + r[2]);
        var bottom = known.Max(r => r[1] + r[3]);
        return [left, top, right - left, bottom - top];
    }

    private static bool HasLetter(string text) => text.Any(char.IsLetter);

    /// <summary>
    /// Overlapping merged cells share a position. Per position prefer a single-line cell over an aggregated multi-line one, then drop a cell that
    /// repeats the text of an earlier cell whose column span covers it. Spans alone are not trusted: real output reports a span of 2 on a header
    /// ("Qty") while the next column still holds its own cell ("Price"), so a covered cell with different text is kept.
    /// </summary>
    private static List<Cell> DropCombined(List<Cell> row)
    {
        return row.Where(cell => !IsCombined(cell)).ToList();

        // A cell whose words are exactly those of two or more neighbouring cells lying inside it, in order: purchase_order_01's header came back
        // with "QTY UNIT" and "QTY UNIT PRICE" beside "QTY", "UNIT" and "PRICE", and "QTY UNIT" was taken as an extra column, so quantities
        // and units went under the wrong headers.
        bool IsCombined(Cell cell)
        {
            if (cell.Rect is not { } r)
            {
                return false;
            }

            var inside = row.Where(o => o != cell && o.Rect is { } box && box[0] + (box[2] / 2) >= r[0] - 4m && box[0] + (box[2] / 2) <= r[0] + r[2] + 4m)
                .OrderBy(o => o.Rect![0])
                .ToList();
            var words = Words(cell.Text);
            for (var i = 0; i < inside.Count; i++)
            {
                for (var j = i + 2; j <= inside.Count; j++)
                {
                    if (Words(string.Join(' ', inside.Skip(i).Take(j - i).Select(o => o.Text))).SequenceEqual(words))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static string[] Words(string text) => text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static List<Cell> KeepDistinct(List<Cell> row)
    {
        var onePerPosition = new List<Cell>();
        foreach (var group in row.GroupBy(c => c.Col).OrderBy(g => g.Key))
        {
            var primary = group.FirstOrDefault(c => c.IsSingleLine) ?? group.First();
            onePerPosition.Add(primary);
            // A cell given the same column number but lying elsewhere on the line (no horizontal overlap) is a different cell, not a repeat:
            // a scan gave a merged "$1,200.00 $1,100.00" the column number of the item name beside it.
            onePerPosition.AddRange(group.Where(c => c != primary && !string.Equals(c.Text, primary.Text, StringComparison.OrdinalIgnoreCase) && Apart(c, primary)));
        }

        static bool Apart(Cell a, Cell b) =>
            a.Rect is { } ra && b.Rect is { } rb && Math.Min(ra[0] + ra[2], rb[0] + rb[2]) - Math.Max(ra[0], rb[0]) <= 0;

        var kept = new List<Cell>();
        foreach (var cell in onePerPosition)
        {
            var repeatsCoveringCell = kept.Any(k => cell.Col > k.Col && cell.Col < k.Col + Math.Max(1, k.ColSpan)
                && string.Equals(cell.Text, k.Text, StringComparison.OrdinalIgnoreCase)
                && (cell.Rect is not { } cr || k.Rect is not { } kr || (cr[0] + (cr[2] / 2) >= kr[0] && cr[0] + (cr[2] / 2) <= kr[0] + kr[2])));
            if (!repeatsCoveringCell)
            {
                kept.Add(cell);
            }
        }

        return kept;
    }

    private static List<Cell> ReadCells(JsonElement table, Func<decimal[], string[]>? recover = null)
    {
        var raw = new List<(int Row, int Col, int ColSpan, string[] Lines, decimal[]? Rect)>();
        if (!table.TryGetProperty("Rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var rowIndex = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var fallbackRow = rowIndex++;
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("Cells", out var rowCells) || rowCells.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var ordinal = 0;
            foreach (var cell in rowCells.EnumerateArray())
            {
                var fallbackCol = ordinal++;
                if (cell.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                raw.Add((Int(cell, "RowStart") ?? fallbackRow, Int(cell, "ColStart") ?? fallbackCol, Int(cell, "ColSpan") ?? 1, Split(CellText(cell)), Rect(cell)));
            }
        }

        // A scan the engine could not read gives a grid of empty cells (a header row with no text). The boxes are still right, so when at
        // least half of the cells are empty each cell is read again from the OCR words lying inside its box.
        if (recover is not null && raw.Count >= 4 && raw.Count(c => c.Lines.Length == 0 && c.Rect is not null) * 2 >= raw.Count)
        {
            // Only the empty cells: a cell the engine did read keeps its text.
            raw = raw.Select(c => c.Lines.Length == 0 && c.Rect is { } rect ? (c.Row, c.Col, c.ColSpan, recover(rect), c.Rect) : c).ToList();
        }

        return raw.Where(c => c.Lines.Length > 0).Select(c => new Cell(c.Row, c.Col, c.ColSpan, c.Lines, c.Rect)).ToList();
    }
    private static string[] Split(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string CellText(JsonElement cell)
    {
        if (!cell.TryGetProperty("Content", out var content))
        {
            return cell.TryGetProperty("Text", out var direct) && direct.ValueKind == JsonValueKind.String ? direct.GetString() ?? string.Empty : string.Empty;
        }

        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString() ?? string.Empty,
            JsonValueKind.Object => Property(content, "Text") ?? Property(content, "Value") ?? string.Empty,
            JsonValueKind.Array => string.Join('\n', content.EnumerateArray().Select(CellText).Where(t => t.Length > 0)),
            _ => string.Empty
        };
    }

    private static string? Property(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static decimal[]? Rect(JsonElement cell)
    {
        if (!cell.TryGetProperty("Rect", out var rect) || rect.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = rect.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out _)).Select(v => v.GetDecimal()).ToArray();
        return values.Length >= 4 ? values : null;
    }
}
