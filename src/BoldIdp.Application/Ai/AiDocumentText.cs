using System.Text;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;

namespace BoldIdp.Application.Ai;

/// <summary>A box on a page, in the unit given by <see cref="PageWidth"/>/<see cref="PageHeight"/> when known.</summary>
public sealed record AiBox(int PageNumber, decimal X, decimal Y, decimal Width, decimal Height, decimal? PageWidth, decimal? PageHeight)
{
    public static AiBox Union(IReadOnlyList<AiBox> boxes)
    {
        var left = boxes.Min(b => b.X);
        var top = boxes.Min(b => b.Y);
        var right = boxes.Max(b => b.X + b.Width);
        var bottom = boxes.Max(b => b.Y + b.Height);
        return boxes[0] with { X = left, Y = top, Width = right - left, Height = bottom - top };
    }

    public string ToLocationMetadata() => System.Text.Json.JsonSerializer.Serialize(new LocationMetadata
    {
        PageNumber = PageNumber,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        PageWidth = PageWidth,
        PageHeight = PageHeight,
    });
}

/// <summary>A word of an entry: where it starts in the entry's text, and its box.</summary>
public sealed record AiWord(int Start, int Length, AiBox Box);

/// <summary>
/// One line (<c>L12</c>) or table cell (<c>T1.R3.C4</c>) as the LLM sees it, with the box and word boxes used to place a returned value.
/// <see cref="PageNumber"/> is 0 and <see cref="Box"/> null when only plain text was available.
/// </summary>
public sealed record AiTextEntry(string Id, int PageNumber, string Text, AiBox? Box, IReadOnlyList<AiWord> Words);

/// <summary>
/// The document as the LLM reads it (requirements FR-4): every line and table cell with an ID, so the answer can say where each value is
/// and C# can check it (grounding). Lines come from OCR or the PDF text layer, with word boxes; without them, from the extracted text
/// (no boxes). Table cells come from the extractor's tables. Pure.
/// </summary>
public static class AiDocumentText
{
    public static IReadOnlyList<AiTextEntry> Build(IReadOnlyList<OcrTextLine>? lines, NormalizedExtractionResult? normalized, string? fallbackText)
    {
        var entries = new List<AiTextEntry>();
        var number = 0;
        if (lines is { Count: > 0 })
        {
            foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).OrderBy(l => l.PageNumber).ThenBy(l => l.Y).ThenBy(l => l.X))
            {
                var box = new AiBox(line.PageNumber, line.X, line.Y, line.Width, line.Height, line.ImageWidth, line.ImageHeight);
                entries.Add(new AiTextEntry($"L{++number}", line.PageNumber, OneLine(line.Text), box, Words(line, box)));
            }
        }
        else
        {
            var text = !string.IsNullOrWhiteSpace(normalized?.Text) ? normalized!.Text : fallbackText ?? string.Empty;
            foreach (var part in text.Split('\n').Select(OneLine).Where(t => t.Length > 0))
            {
                entries.Add(new AiTextEntry($"L{++number}", 0, part, null, []));
            }
        }

        var tableNumber = 0;
        foreach (var table in normalized?.Tables ?? [])
        {
            tableNumber++;
            var page = table.PageNumber ?? 0;
            var size = normalized!.Pages.FirstOrDefault(p => p.PageNumber == page);
            for (var r = 0; r < table.Rows.Count; r++)
            {
                foreach (var cell in table.Rows[r].Cells)
                {
                    var text = OneLine(cell.Text);
                    if (text.Length == 0) continue;
                    AiBox? box = cell.Bounds.Count >= 4
                        ? new AiBox(page, (decimal)cell.Bounds[0], (decimal)cell.Bounds[1], (decimal)cell.Bounds[2], (decimal)cell.Bounds[3],
                            (decimal?)size?.Width, (decimal?)size?.Height)
                        : null;
                    entries.Add(new AiTextEntry($"T{tableNumber}.R{r + 1}.C{cell.ColumnIndex + 1}", page, text, box, []));
                }
            }
        }

        return entries;
    }

    /// <summary>The entries as sent: one per line, <c>[ID] text</c>.</summary>
    public static string Render(IEnumerable<AiTextEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries) sb.Append('[').Append(e.Id).Append("] ").Append(e.Text).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Splits the entries into parts of at most <paramref name="maxChars"/> rendered characters, keeping whole pages together where they fit
    /// and every table's cells together where the table fits.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<AiTextEntry>> Split(IReadOnlyList<AiTextEntry> entries, int maxChars)
    {
        var parts = new List<IReadOnlyList<AiTextEntry>>();
        var current = new List<AiTextEntry>();
        var size = 0;
        foreach (var group in Groups(entries))
        {
            var groupSize = group.Sum(Length);
            if (size > 0 && size + groupSize > maxChars)
            {
                parts.Add(current);
                current = new List<AiTextEntry>();
                size = 0;
            }

            if (groupSize <= maxChars)
            {
                current.AddRange(group);
                size += groupSize;
                continue;
            }

            // One page (or table) larger than a whole part: split it by entries.
            foreach (var entry in group)
            {
                if (size > 0 && size + Length(entry) > maxChars)
                {
                    parts.Add(current);
                    current = new List<AiTextEntry>();
                    size = 0;
                }

                current.Add(entry);
                size += Length(entry);
            }
        }

        if (current.Count > 0) parts.Add(current);
        return parts;
    }

    private static int Length(AiTextEntry e) => e.Id.Length + e.Text.Length + 4;

    /// <summary>Lines grouped by page, then each table's cells as one group.</summary>
    private static IEnumerable<IReadOnlyList<AiTextEntry>> Groups(IReadOnlyList<AiTextEntry> entries)
    {
        foreach (var page in entries.Where(e => e.Id[0] == 'L').GroupBy(e => e.PageNumber)) yield return page.ToList();
        foreach (var table in entries.Where(e => e.Id[0] == 'T').GroupBy(e => e.Id[..e.Id.IndexOf('.')])) yield return table.ToList();
    }

    private static string OneLine(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    /// <summary>Each word's position in the line text (words are found in order), with its box in the line's unit.</summary>
    private static IReadOnlyList<AiWord> Words(OcrTextLine line, AiBox lineBox)
    {
        if (line.Words is not { Count: > 0 }) return [];
        var text = OneLine(line.Text);
        var words = new List<AiWord>();
        var cursor = 0;
        foreach (var word in line.Words)
        {
            var w = OneLine(word.Text);
            if (w.Length == 0) continue;
            var at = text.IndexOf(w, cursor, StringComparison.Ordinal);
            if (at < 0) continue;
            words.Add(new AiWord(at, w.Length, lineBox with { X = word.X, Y = word.Y, Width = word.Width, Height = word.Height }));
            cursor = at + w.Length;
        }

        return words;
    }
}
