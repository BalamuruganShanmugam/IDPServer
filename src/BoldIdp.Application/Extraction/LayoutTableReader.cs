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

        // Pass 1: "Label: value" lines inside any cell (single or aggregated multi-line cells).
        var consumed = new HashSet<Cell>();
        foreach (var cell in cells)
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
            foreach (var row in plainRows.Skip(headerIndex + 1).Where(r => r.Count == header.Count))
            {
                for (var i = 0; i < row.Count; i++)
                {
                    if (tryPair(normalizeLabel(header[i].Text), row[i].Text) is { } pair)
                    {
                        Add(pair.Name, pair.Value, row[i].Rect, GridShape);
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
            onePerPosition.Add(group.FirstOrDefault(c => c.IsSingleLine) ?? group.First());
        }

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
