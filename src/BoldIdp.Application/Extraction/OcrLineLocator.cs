using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Narrows a field's highlight to the words (or, without word boxes, the OCR line(s)) that hold its value. On a scanned image the extractor can
/// return the whole body of the page as one block (an invoice came back as a single "Chart" object with no line positions), so every field found
/// in it got the block's box and the viewer highlighted most of the page; a form laid out as a table gives each value its whole cell, which is
/// much wider than the text. The lines come from OCR (a scan) or from the PDF's own text layer (a PDF), with their words' boxes when known.
/// <para>
/// With word boxes, the highlight becomes the words inside the field's box whose text is the value: one run of words, or a run across the
/// following lines for a value that wraps. When the value occurs more than once in the box, the occurrence on the label's line (or on the line
/// below the label, for a label printed above its value) is used; a short value (under four letters and digits) with no such anchor is not
/// placed by its words but by the line matching below, as before. Without word boxes the earlier line matching is used: inside the field's block, the line whose text contains the
/// value (preferring one that also holds its label), or for a value made of several parts ("Acme Corporation, 456 Business Blvd, New York, NY
/// 10001") one line per part. A table cell gets its own words, on the line of its row (the line that holds all of that row's values).
/// </para>
/// <para>
/// Boxes are scaled to the extractor's page size (OCR reports image pixels, the extractor points; a PDF text layer is already in points); without
/// both sizes nothing is changed. A field whose value is not found keeps its box. Pure.
/// </para>
/// </summary>
public static class OcrLineLocator
{
    private const decimal Tolerance = 2m;

    /// <summary>Refines the location of <paramref name="fields"/> in place and returns how many were narrowed.</summary>
    public static int Refine(IList<ExtractedField> fields, IReadOnlyList<OcrTextLine>? lines)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (lines is null || lines.Count == 0 || fields.Count == 0)
        {
            return 0;
        }

        var rowOf = TableRows(fields);
        var refined = 0;
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (string.IsNullOrWhiteSpace(field.LocationMetadata) || Read(field.LocationMetadata) is not { } location)
            {
                continue;
            }

            // OCR measures in image pixels; the extractor's boxes use the page size it reports. Without both sizes the units cannot be matched,
            // so the field keeps its box rather than getting one in the wrong place.
            var pageLines = lines.Where(l => l.PageNumber == location.PageNumber)
                .Select(l => ToPageUnits(l, location))
                .Where(l => l is not null)
                .Select(l => l!)
                .OrderBy(l => l.Y).ThenBy(l => l.X)
                .ToList();
            rowOf.TryGetValue(i, out var rowValues);
            // OCR can place words off a dark band (purchase_order_01: PO TOTAL read below its band): words lying mostly outside the field's box
            // are not used, and the line matching below (which leaves a one-row box alone) decides.
            if (MatchWords(field, rowValues, location, pageLines) is { } words && MostlyInside(words, location))
            {
                // The highlight covers the label and the value together: the label's words on the value's line are added (not for table cells,
                // whose label is the column header).
                var box = rowValues is null && field.TableId is null ? WithLabelWords(field, words, location, pageLines) : words;
                location.X = box.X;
                location.Y = box.Y;
                location.Width = box.Width;
                location.Height = box.Height;
                field.LocationMetadata = JsonSerializer.Serialize(location);
                refined++;
                continue;
            }

            var inside = pageLines.Where(l => IsInside(l, location)).ToList();
            if (inside.Count < 2)
            {
                continue;
            }

            // A box about one row tall (a label and value cell, a table cell) is already in the right place; narrowing is for large blocks.
            // purchase_order_01: the PO TOTAL box (44 units tall) was moved to an OCR line read off the dark band, below the band.
            if (IsAboutOneRow(location, inside))
            {
                continue;
            }

            var match = rowValues is not null ? MatchRow(rowValues, inside) : MatchField(field, inside);
            if (match is null || match.Count == 0)
            {
                continue;
            }

            var left = match.Min(l => l.X);
            var top = match.Min(l => l.Y);
            location.X = left;
            location.Y = top;
            location.Width = match.Max(l => l.X + l.Width) - left;
            location.Height = match.Max(l => l.Y + l.Height) - top;
            field.LocationMetadata = JsonSerializer.Serialize(location);
            refined++;
        }

        return refined;
    }

    /// <summary>True when at least half of the words' height lies within the field's box.</summary>
    private static bool MostlyInside((decimal X, decimal Y, decimal Width, decimal Height) words, LocationMetadata location)
    {
        if (words.Height <= 0)
        {
            return false;
        }

        var overlap = Math.Min(words.Y + words.Height, location.Y + location.Height) - Math.Max(words.Y, location.Y);
        return overlap >= words.Height / 2;
    }

    /// <summary>True when the box is no taller than about two and a half of the OCR lines inside it: one row, not a block.</summary>
    private static bool IsAboutOneRow(LocationMetadata location, IReadOnlyList<OcrTextLine> inside)
    {
        var heights = inside.Select(l => l.Height).Where(h => h > 0).OrderBy(h => h).ToList();
        return heights.Count > 0 && location.Height <= 2.5m * heights[heights.Count / 2];
    }

    /// <summary>
    /// The value's word box widened to the label's words: on a line level with the value, inside the field's box and left of the value, the
    /// closest run of words that spells the label. Without such words the value's box is kept.
    /// </summary>
    private static (decimal X, decimal Y, decimal Width, decimal Height) WithLabelWords(ExtractedField field, (decimal X, decimal Y, decimal Width, decimal Height) value,
        LocationMetadata location, List<OcrTextLine> pageLines)
    {
        var label = Key(field.SourceLabel ?? field.Name);
        if (label.Length == 0)
        {
            return value;
        }

        var middle = value.Y + (value.Height / 2);
        foreach (var line in pageLines.Where(l => l.Words is { Count: > 0 } && middle >= l.Y && middle <= l.Y + l.Height))
        {
            var words = line.Words!.Where(w => w.X + w.Width <= value.X + Tolerance && IsInside(w.X, w.Y, w.Width, w.Height, location)).OrderBy(w => w.X).ToList();
            // The closest run before the value: latest start first, shortest end.
            for (var start = words.Count - 1; start >= 0; start--)
            {
                var text = string.Empty;
                for (var end = start; end < words.Count; end++)
                {
                    text += Key(words[end].Text);
                    if (!text.Contains(label, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var left = Math.Min(words[start].X, value.X);
                    var top = Math.Min(words.Skip(start).Take(end - start + 1).Min(w => w.Y), value.Y);
                    var right = value.X + value.Width;
                    var bottom = Math.Max(words.Skip(start).Take(end - start + 1).Max(w => w.Y + w.Height), value.Y + value.Height);
                    return (left, top, right - left, bottom - top);
                }
            }
        }

        return value;
    }

    /// <summary>Shortest value (in letters and digits) that is placed without its label's line to anchor it.</summary>
    private const int MinUnanchoredKeyLength = 4;

    private sealed record PlacedWord(int Line, string Key, decimal X, decimal Y, decimal Width, decimal Height);

    /// <summary>
    /// The box of the words inside the field's box that spell its value, or null when the lines have no word boxes or the value is not found.
    /// For a table cell, a run on its row's line is preferred.
    /// </summary>
    private static (decimal X, decimal Y, decimal Width, decimal Height)? MatchWords(ExtractedField field, IReadOnlyList<string>? rowValues, LocationMetadata location, List<OcrTextLine> pageLines)
    {
        var value = Key(field.Value);
        if (value.Length == 0 || pageLines.All(l => l.Words is not { Count: > 0 }))
        {
            return null;
        }

        var words = new List<PlacedWord>();
        for (var l = 0; l < pageLines.Count; l++)
        {
            foreach (var word in pageLines[l].Words ?? [])
            {
                var placed = new PlacedWord(l, Key(word.Text), word.X, word.Y, word.Width, word.Height);
                if (placed.Key.Length > 0 && IsInside(placed.X, placed.Y, placed.Width, placed.Height, location))
                {
                    words.Add(placed);
                }
            }
        }

        var runs = Runs(words, value);
        if (runs.Count == 0)
        {
            return null;
        }

        (int Start, int End)? chosen = null;
        if (rowValues is not null)
        {
            var row = rowValues.Select(Key).Where(k => k.Length > 0).ToList();
            chosen = runs.Cast<(int Start, int End)?>().FirstOrDefault(r => row.All(k => Key(pageLines[words[r!.Value.Start].Line].Text).Contains(k, StringComparison.Ordinal)));
        }

        if (chosen is null)
        {
            var label = Key(field.SourceLabel ?? field.Name);
            var anchored = label.Length == 0 ? new List<(int Start, int End)>() : runs.Where(r => Anchored(words[r.Start].Line, label, pageLines)).ToList();
            if (anchored.Count > 0)
            {
                chosen = anchored[0];
            }
            else if (runs.Count == 1 || value.Length >= MinUnanchoredKeyLength)
            {
                chosen = runs[0];
            }
        }

        if (chosen is not { } run)
        {
            return null;
        }

        var span = words.Skip(run.Start).Take(run.End - run.Start + 1).ToList();
        var left = span.Min(w => w.X);
        var top = span.Min(w => w.Y);
        return (left, top, span.Max(w => w.X + w.Width) - left, span.Max(w => w.Y + w.Height) - top);
    }

    /// <summary>
    /// Every shortest run of consecutive words (in reading order, across lines) whose letters and digits contain the value's: it starts at a
    /// word the value needs and ends at the first word that completes it.
    /// </summary>
    private static List<(int Start, int End)> Runs(List<PlacedWord> words, string value)
    {
        var runs = new List<(int Start, int End)>();
        for (var start = 0; start < words.Count; start++)
        {
            var text = string.Empty;
            for (var end = start; end < words.Count; end++)
            {
                text += words[end].Key;
                if (text.Contains(value, StringComparison.Ordinal))
                {
                    // Shortest: the run must need its first word too.
                    if (!text[words[start].Key.Length..].Contains(value, StringComparison.Ordinal))
                    {
                        runs.Add((start, end));
                    }

                    break;
                }

                // Stop once the run is longer than the value plus one word on each side could explain.
                if (text.Length > value.Length + words[start].Key.Length + words[end].Key.Length)
                {
                    break;
                }
            }
        }

        return runs;
    }

    /// <summary>The label is on the run's line, or on the line just above it (a label printed over its value).</summary>
    private static bool Anchored(int line, string label, List<OcrTextLine> lines)
    {
        if (Key(lines[line].Text).Contains(label, StringComparison.Ordinal))
        {
            return true;
        }

        var above = lines.Take(line).Where(l => l.Y + l.Height <= lines[line].Y + 1m && Overlap(l, lines[line]))
            .OrderByDescending(l => l.Y).FirstOrDefault();
        return above is not null && Key(above.Text).Contains(label, StringComparison.Ordinal);
    }

    private static bool Overlap(OcrTextLine a, OcrTextLine b) => a.X < b.X + b.Width && b.X < a.X + a.Width;

    private static List<OcrTextLine>? MatchField(ExtractedField field, List<OcrTextLine> lines)
    {
        var value = Key(field.Value);
        if (value.Length == 0)
        {
            return null;
        }

        var label = Key(field.Name);
        var holding = lines.Where(l => Key(l.Text).Contains(value, StringComparison.Ordinal)).ToList();
        if (holding.Count > 0)
        {
            var withLabel = label.Length > 0 ? holding.Where(l => Key(l.Text).Contains(label, StringComparison.Ordinal)).ToList() : [];
            if (withLabel.Count > 0)
            {
                return [withLabel[0]];
            }

            // The label read as its own line beside the value ("Pet Deposit:" ... "$300.00"): the highlight covers both.
            var valueLine = holding[0];
            var middle = valueLine.Y + (valueLine.Height / 2);
            var labelLine = label.Length == 0 ? null : lines
                .Where(l => l != valueLine && l.X + l.Width <= valueLine.X + Tolerance && middle >= l.Y && middle <= l.Y + l.Height
                    && Key(l.Text).Contains(label, StringComparison.Ordinal))
                .OrderByDescending(l => l.X)
                .FirstOrDefault();
            return labelLine is null ? [valueLine] : [labelLine, valueLine];
        }

        // A value joined from several lines: every part must be found, each on its own line.
        var parts = field.Value.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Key).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2)
        {
            return null;
        }

        var found = new List<OcrTextLine>();
        foreach (var part in parts)
        {
            var line = lines.FirstOrDefault(l => Key(l.Text).Contains(part, StringComparison.Ordinal));
            if (line is null)
            {
                return null;
            }

            if (!found.Contains(line))
            {
                found.Add(line);
            }
        }

        return found;
    }

    private static List<OcrTextLine>? MatchRow(IReadOnlyList<string> rowValues, List<OcrTextLine> lines)
    {
        var keys = rowValues.Select(Key).Where(k => k.Length > 0).ToList();
        if (keys.Count == 0)
        {
            return null;
        }

        var line = lines.FirstOrDefault(l => keys.All(k => Key(l.Text).Contains(k, StringComparison.Ordinal)));
        return line is null ? null : [line];
    }

    /// <summary>Table cells grouped into rows: within one table id, a row ends when a column name comes round again.</summary>
    private static Dictionary<int, IReadOnlyList<string>> TableRows(IList<ExtractedField> fields)
    {
        var rowOf = new Dictionary<int, IReadOnlyList<string>>();
        var current = new List<int>();
        string? tableId = null;

        void Close()
        {
            var values = current.Select(i => fields[i].Value).ToList();
            foreach (var index in current)
            {
                rowOf[index] = values;
            }

            current = [];
        }

        for (var i = 0; i < fields.Count; i++)
        {
            var id = fields[i].TableId;
            if (id is null)
            {
                continue;
            }

            if (id != tableId || current.Any(c => string.Equals(fields[c].Name, fields[i].Name, StringComparison.OrdinalIgnoreCase)))
            {
                Close();
                tableId = id;
            }

            current.Add(i);
        }

        Close();
        return rowOf;
    }

    private static OcrTextLine? ToPageUnits(OcrTextLine line, LocationMetadata location)
    {
        if (line.ImageWidth is not > 0m || line.ImageHeight is not > 0m || location.PageWidth is not > 0m || location.PageHeight is not > 0m)
        {
            return null;
        }

        var sx = location.PageWidth.Value / line.ImageWidth.Value;
        var sy = location.PageHeight.Value / line.ImageHeight.Value;
        var words = line.Words?.Select(w => w with { X = w.X * sx, Y = w.Y * sy, Width = w.Width * sx, Height = w.Height * sy }).ToList();
        return line with { X = line.X * sx, Y = line.Y * sy, Width = line.Width * sx, Height = line.Height * sy, Words = words };
    }

    private static bool IsInside(OcrTextLine line, LocationMetadata block) => IsInside(line.X, line.Y, line.Width, line.Height, block);

    private static bool IsInside(decimal x, decimal y, decimal width, decimal height, LocationMetadata block)
    {
        var centreX = x + (width / 2);
        var centreY = y + (height / 2);
        return centreX >= block.X - Tolerance && centreX <= block.X + block.Width + Tolerance
            && centreY >= block.Y - Tolerance && centreY <= block.Y + block.Height + Tolerance;
    }

    private static LocationMetadata? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<LocationMetadata>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Letters and digits only, lower case: OCR spacing and punctuation differ between the extractor and the OCR pass.</summary>
    private static string Key(string? text) =>
        string.Concat((text ?? string.Empty).Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
