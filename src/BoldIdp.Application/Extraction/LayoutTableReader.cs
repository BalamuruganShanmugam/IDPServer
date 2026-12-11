using System.Text.Json;

namespace BoldIdp.Application.Extraction;

/// <summary>One field read from a layout table: a label, its value, the value cell's bounds (x, y, width, height) when known, and which kind of table shape produced it.</summary>
internal sealed record LayoutTableField(string Name, string Value, decimal[]? Rect, string Shape);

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

    public static IReadOnlyList<LayoutTableField> Read(JsonElement table, Func<string, string, (string Name, string Value)?> tryPair, Func<string, string> normalizeLabel)
    {
        var cells = ReadCells(table);
        var result = new List<LayoutTableField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string name, string value, decimal[]? rect, string shape)
        {
            if (!seen.Add(name.ToLowerInvariant() + "\u0001" + value) && shape == KeyValueShape)
            {
                return;
            }

            result.Add(new LayoutTableField(name, value, rect, shape));
        }

        // Pass 1: "Label: value" lines inside any cell (single or aggregated multi-line cells). A cell just right of a "Label:" cell is that
        // label's value and is left to pass 2, even when it holds a colon itself: on a contract the value cell "NDA-2024-7756 Effective Date:
        // 11/15/2024" was read as a field named "Nda-2024-7756 effective date" and "Contract No:" lost its value. The value is split later.
        var valueCells = cells.GroupBy(c => c.Row)
            .SelectMany(g =>
            {
                var row = KeepDistinct(g.OrderBy(c => c.Col).ToList());
                return row.Where((c, i) => i > 0 && row[i - 1].IsSingleLine && row[i - 1].Lines[0].TrimEnd().EndsWith(':'));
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
                    Add(pair.Name, pair.Value, cell.Rect, KeyValueShape);
                }
            }
        }

        // Pass 2: one kept cell per position, rows in order, cells in column order.
        var rows = cells.Where(c => !consumed.Contains(c))
            .GroupBy(c => c.Row)
            .OrderBy(g => g.Key)
            .Select(g => KeepDistinct(g.OrderBy(c => c.Col).ToList()))
            .Where(r => r.Count > 0)
            .ToList();

        var plainRows = new List<List<Cell>>();
        foreach (var row in rows)
        {
            var rest = new List<Cell>();
            for (var i = 0; i < row.Count; i++)
            {
                var label = row[i];
                if (label.IsSingleLine && label.Lines[0].TrimEnd().EndsWith(':') && i + 1 < row.Count)
                {
                    var value = row[i + 1];
                    if (tryPair(StripColon(label.Lines[0]), value.Text) is { } pair)
                    {
                        Add(pair.Name, pair.Value, value.Rect, KeyValueShape);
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

        var columns = plainRows.SelectMany(r => r.Select(c => c.Col)).Distinct().Count();
        var headerIndex = columns >= 3 ? plainRows.FindIndex(r => r.Count >= 3 && r.All(c => HasLetter(c.Text))) : -1;
        if (headerIndex >= 0)
        {
            var header = plainRows[headerIndex];
            foreach (var row in plainRows.Skip(headerIndex + 1))
            {
                // Footer rows (subtotal, tax, total) are not line items.
                if (FooterLabel.IsMatch(row[0].Text))
                {
                    continue;
                }

                foreach (var (head, text, rect) in SplitMergedCells(header, AlignToHeader(header, row)))
                {
                    if (tryPair(normalizeLabel(head.Text), text) is { } pair)
                    {
                        Add(pair.Name, pair.Value, rect, GridShape);
                    }
                }
            }

            return result;
        }

        foreach (var row in plainRows.Where(r => r.Count == 2 && HasLetter(r[0].Text)))
        {
            if (tryPair(normalizeLabel(row[0].Text), row[1].Text) is { } pair)
            {
                Add(pair.Name, pair.Value, row[1].Rect, KeyValueShape);
            }
        }

        return result;
    }

    /// <summary>Footer lines of an item table (subtotal, tax, total, ...). Also used by <see cref="TextTableReader"/>.</summary>
    internal static readonly System.Text.RegularExpressions.Regex FooterLabel = new(
        @"^\s*(sub\s*-?\s*total|grand\s+total|total(\s+(due|amount|tax))?|(sales\s+)?tax|vat|gst|balance(\s+due)?|amount\s+due|discount|shipping|freight)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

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
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var trailing = 0;
        while (trailing < tokens.Length && NumericToken.IsMatch(tokens[tokens.Length - 1 - trailing])) trailing++;

        if (tokens.Length == count && trailing == count) return tokens;
        if (trailing == count - 1 && tokens.Length > trailing)
        {
            var lead = string.Join(' ', tokens.Take(tokens.Length - trailing));
            return [lead, .. tokens.Skip(tokens.Length - trailing)];
        }

        return null;
    }

    private static string StripColon(string label) => label.TrimEnd().TrimEnd(':').Trim();

    private static bool HasLetter(string text) => text.Any(char.IsLetter);

    /// <summary>
    /// Overlapping merged cells share a position. Per position prefer a single-line cell over an aggregated multi-line one, then drop a cell that
    /// repeats the text of an earlier cell whose column span covers it. Spans alone are not trusted: real output reports a span of 2 on a header
    /// ("Qty") while the next column still holds its own cell ("Price"), so a covered cell with different text is kept.
    /// </summary>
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
                && string.Equals(cell.Text, k.Text, StringComparison.OrdinalIgnoreCase));
            if (!repeatsCoveringCell)
            {
                kept.Add(cell);
            }
        }

        return kept;
    }

    private static List<Cell> ReadCells(JsonElement table)
    {
        var cells = new List<Cell>();
        if (!table.TryGetProperty("Rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return cells;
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

                var lines = Split(CellText(cell));
                if (lines.Length == 0)
                {
                    continue;
                }

                cells.Add(new Cell(Int(cell, "RowStart") ?? fallbackRow, Int(cell, "ColStart") ?? fallbackCol, Int(cell, "ColSpan") ?? 1, lines, Rect(cell)));
            }
        }

        return cells;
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
