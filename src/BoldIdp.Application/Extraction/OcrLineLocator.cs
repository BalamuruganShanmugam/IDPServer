using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Narrows a field's highlight to the OCR line(s) that hold its value. On a scanned image the extractor can return the whole body of the page as
/// one block (an invoice came back as a single "Chart" object with no line positions), so every field found in it got the block's box and the
/// viewer highlighted most of the page. OCR reads the same image line by line with positions; this finds, inside the field's block, the line
/// whose text contains the field's value (preferring one that also holds its label), or for a value made of several parts ("Acme Corporation,
/// 456 Business Blvd, New York, NY 10001") one line per part, and uses their combined box. A table cell gets the line of its row (the line that
/// holds all of that row's values). OCR boxes are in image pixels and are scaled to the extractor's page size (it reports points, three quarters
/// of a pixel); without both sizes nothing is changed. A field whose block is a single line, or whose value is not found, keeps its box. Pure.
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
            var inside = lines.Where(l => l.PageNumber == location.PageNumber)
                .Select(l => ToPageUnits(l, location))
                .Where(l => l is not null && IsInside(l, location))
                .Select(l => l!)
                .ToList();
            if (inside.Count < 2)
            {
                continue;
            }

            var match = rowOf.TryGetValue(i, out var rowValues) ? MatchRow(rowValues, inside) : MatchField(field, inside);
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
            return [(withLabel.Count > 0 ? withLabel : holding)[0]];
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
        return line with { X = line.X * sx, Y = line.Y * sy, Width = line.Width * sx, Height = line.Height * sy };
    }

    private static bool IsInside(OcrTextLine line, LocationMetadata block)
    {
        var centreX = line.X + (line.Width / 2);
        var centreY = line.Y + (line.Height / 2);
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
