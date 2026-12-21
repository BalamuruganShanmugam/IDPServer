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
            var exact = MatchWords(field, rowValues, location, pageLines);
            var found = exact ?? (rowValues is null ? WordsAfterLabel(field, location, pageLines) : null) ?? (field.TableId is not null ? WordsInCell(location, pageLines) : null);
            if (exact is null && found is { } partial)
            {
                found = FitToValue(field, partial, location, pageLines);
            }

            if (found is { } words && MostlyInside(words, location))
            {
                // The highlight covers the value's words only, never its label.
                // Table cells and plain fields alike.
                var box = words;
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

            // The value's own words were not found (OCR misread the cell, "1" as "fiL"), but its row's line was: the first cell of the row is the
            // line's leftmost word and the last cell its rightmost, so the highlight is that word rather than the whole row.
            if (rowValues is not null && match.Count == 1 && match[0].Words is { Count: > 0 } rowWords)
            {
                var ordinal = Enumerable.Range(0, i).Count(j => rowOf.TryGetValue(j, out var other) && ReferenceEquals(other, rowValues));
                if (ordinal == 0 || ordinal == rowValues.Count - 1)
                {
                    var edge = ordinal == 0 ? rowWords.OrderBy(w => w.X).First() : rowWords.OrderByDescending(w => w.X).First();
                    location.X = edge.X;
                    location.Y = edge.Y;
                    location.Width = edge.Width;
                    location.Height = edge.Height;
                    field.LocationMetadata = JsonSerializer.Serialize(location);
                    refined++;
                    continue;
                }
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

        RefineCells(fields, lines);
        return refined;
    }

    /// <summary>
    /// A pair read from a table row keeps the box of its label cell and of its value cell as well as the joint box. Each is narrowed on its own to
    /// the words of the label, or of the value, so a row placed as table cells highlights one cell at a time.
    /// </summary>
    private static void RefineCells(IList<ExtractedField> fields, IReadOnlyList<OcrTextLine> lines)
    {
        foreach (var field in fields.Where(f => f.LabelLocationMetadata is not null || f.ValueLocationMetadata is not null))
        {
            var label = new ExtractedField { Value = field.Name, LocationMetadata = field.LabelLocationMetadata };
            var value = new ExtractedField { Value = field.Value, LocationMetadata = field.ValueLocationMetadata };
            Refine([label, value], lines);
            field.LabelLocationMetadata = label.LocationMetadata;
            field.ValueLocationMetadata = value.LocationMetadata;
        }
    }

    /// <summary>
    /// Words found without matching the value cover less than the value. When the
    /// letters OCR read are a part of the value's, the box grows by the characters missing at each end, at the width of the characters read,
    /// and stays inside the field's own box.
    /// </summary>
    private static (decimal X, decimal Y, decimal Width, decimal Height) FitToValue(ExtractedField field, (decimal X, decimal Y, decimal Width, decimal Height) words, LocationMetadata location, List<OcrTextLine> pageLines)
    {
        var read = pageLines.SelectMany(l => l.Words ?? []).Where(w => IsInside(w.X, w.Y, w.Width, w.Height, location) && w.X >= words.X - Tolerance && w.X + w.Width <= words.X + words.Width + Tolerance
            && w.Y >= words.Y - Tolerance && w.Y + w.Height <= words.Y + words.Height + Tolerance).OrderBy(w => w.X).ToList();
        var key = string.Concat(read.Select(w => Key(w.Text)));
        var value = Key(field.Value);
        var at = key.Length >= 4 ? value.IndexOf(key, StringComparison.Ordinal) : -1;
        if (at < 0 || key.Length == value.Length)
        {
            return words;
        }

        var charWidth = words.Width / key.Length;
        var left = Math.Max(location.X, words.X - (at * charWidth));
        var right = Math.Min(location.X + location.Width, words.X + words.Width + ((value.Length - at - key.Length) * charWidth));
        return (left, words.Y, right - left, words.Height);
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
    /// For a value the OCR read differently from the extractor (masked text such as "***-**-9123"), so its words cannot be found: the words
    /// that follow the field's label on the same OCR line, up to the next word ending in a colon. Null unless exactly one line inside the
    /// field's box holds the label followed by at least one word.
    /// </summary>
    private static (decimal X, decimal Y, decimal Width, decimal Height)? WordsAfterLabel(ExtractedField field, LocationMetadata location, List<OcrTextLine> pageLines)
    {
        var label = Key(field.SourceLabel ?? field.Name);
        if (label.Length == 0)
        {
            return null;
        }

        var found = new List<List<OcrTextWord>>();
        foreach (var line in pageLines.Where(l => l.Words is { Count: > 0 }))
        {
            var words = line.Words!.Where(w => IsInside(w.X, w.Y, w.Width, w.Height, location)).ToList();
            for (var start = 0; start < words.Count; start++)
            {
                var text = string.Empty;
                for (var end = start; end < words.Count && text.Length < label.Length; end++)
                {
                    text += Key(words[end].Text);
                    // The colon may sit on a symbol word of its own ("RECEIPT #:").
                    var last = end;
                    if (text == label && !words[last].Text.TrimEnd().EndsWith(':') && last + 1 < words.Count
                        && !words[last + 1].Text.Any(char.IsLetterOrDigit) && words[last + 1].Text.TrimEnd().EndsWith(':'))
                    {
                        last++;
                    }

                    if (text == label && last + 1 < words.Count && words[last].Text.TrimEnd().EndsWith(':'))
                    {
                        found.Add(words.Skip(last + 1).TakeWhile(w => !w.Text.TrimEnd().EndsWith(':') && !w.Text.StartsWith('(')).ToList());
                    }
                }
            }
        }

        if (found.Count != 1 || found[0].Count == 0)
        {
            return null;
        }

        var span = found[0];
        var left = span.Min(w => w.X);
        var top = span.Min(w => w.Y);
        return (left, top, span.Max(w => w.X + w.Width) - left, span.Max(w => w.Y + w.Height) - top);
    }

    /// <summary>
    /// For a grid cell whose value the OCR read differently ("1" read as "il"): the words the OCR found inside the cell's own box. Used only
    /// when the value's words cannot be found, so the highlight is the cell's printed text and not the whole, mostly empty, cell.
    /// </summary>
    private static (decimal X, decimal Y, decimal Width, decimal Height)? WordsInCell(LocationMetadata location, List<OcrTextLine> pageLines)
    {
        var inside = pageLines.SelectMany(l => l.Words ?? []).Where(w => IsInside(w.X, w.Y, w.Width, w.Height, location)).ToList();
        // A box holding words of several lines is a block, not one cell: its words are not this value.
        if (inside.Count == 0 || inside.Select(w => w.Y).Distinct().Count() > 3)
        {
            return null;
        }

        var left = inside.Min(w => w.X);
        var top = inside.Min(w => w.Y);
        return (left, top, inside.Max(w => w.X + w.Width) - left, inside.Max(w => w.Y + w.Height) - top);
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

        // A run of whole words that spell the value ("cy") comes before one that only contains it across two words ("cubic yard").
        var runs = Runs(words, value).OrderBy(r => string.Concat(words.Skip(r.Start).Take(r.End - r.Start + 1).Select(w => w.Key)) == value ? 0 : 1).ToList();
        if (runs.Count == 0)
        {
            return null;
        }

        (int Start, int End)? chosen = null;
        if (rowValues is not null)
        {
            var row = RowKeys(rowValues);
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

            // The label is not part of the highlight: only the line holding the value.
            return [holding[0]];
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

    /// <summary>
    /// What identifies a table row's OCR line: the row's values of three or more letters and digits when it has two of them. A short value (an item
    /// number "1", a unit "ea") is easily misread by OCR ("fiL"), and one misread cell must not hide the whole row.
    /// </summary>
    private static List<string> RowKeys(IReadOnlyList<string> rowValues)
    {
        var all = rowValues.Select(Key).Where(k => k.Length > 0).ToList();
        var long3 = all.Where(k => k.Length >= 3).ToList();
        return long3.Count >= 2 ? long3 : all;
    }

    private static List<OcrTextLine>? MatchRow(IReadOnlyList<string> rowValues, List<OcrTextLine> lines)
    {
        var keys = RowKeys(rowValues);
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
