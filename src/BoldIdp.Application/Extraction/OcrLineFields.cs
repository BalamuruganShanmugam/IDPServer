using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// A safety net for parts of the page the data extractor skipped. On insurance_claim_02.png it returned nothing between the claim table and
/// "SECTION D" ("Total Claimed: $12,450.00", "Deductible: $1,000.00", "NET PAYABLE $10,950.00", "Adjuster: Gregory Sanders"), while OCR read
/// every one of those lines. An OCR line that no extracted field covers is read for "Label: value" pairs (the same reading as the extractor's
/// lines), or as a short label followed by one amount ("NET PAYABLE $10,950.00"). A field is added only when its label is not already among
/// the fields, so the extractor's own values always win. Added fields carry <see cref="OcrConfidence"/>, low enough to be reviewed. Pure.
/// </summary>
public static class OcrLineFields
{
    /// <summary>Confidence of a field read only from OCR text: below the auto-approval threshold, so a person checks it.</summary>
    public const decimal OcrConfidence = 0.5m;

    private static readonly Regex LabelAmount = new(
        @"^(?<label>\p{L}[\p{L} &/.'-]{1,40}?)\s+(?<value>[$€£₹¥]\s?-?[\d,]+(?:\.\d+)?|-?[\d,]*\d\.\d{2})$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Adds the fields found only in OCR lines to <paramref name="fields"/> and returns how many were added. <paramref name="pageSizes"/> is
    /// the extractor's size of each page; OCR boxes are converted to it. Without OCR lines, sizes or image size nothing is added.
    /// </summary>
    public static int AddMissing(List<ExtractedField> fields, IReadOnlyList<OcrTextLine>? lines, IReadOnlyDictionary<int, (decimal Width, decimal Height)> pageSizes, string source)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(pageSizes);
        if (lines is null || lines.Count == 0)
        {
            return 0;
        }

        var boxes = fields.Select(f => (f.PageNumber, Box: Read(f.LocationMetadata))).Where(b => b.Box is not null).ToList();
        var names = fields.Select(f => Key(f.Name)).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        foreach (var line in JoinSplitLabels(lines))
        {
            if (!pageSizes.TryGetValue(line.PageNumber, out var page) || line.ImageWidth is not > 0m || line.ImageHeight is not > 0m)
            {
                continue;
            }

            var sx = page.Width / line.ImageWidth.Value;
            var sy = page.Height / line.ImageHeight.Value;
            var (x, y, w, h) = (line.X * sx, line.Y * sy, line.Width * sx, line.Height * sy);
            if (boxes.Any(b => b.PageNumber == line.PageNumber && Covers(b.Box!, x, y, w, h)))
            {
                continue;
            }

            foreach (var (name, value) in Pairs(line.Text))
            {
                if (!names.Add(Key(name)))
                {
                    continue;
                }

                fields.Add(new ExtractedField
                {
                    Name = name,
                    Value = value,
                    Confidence = OcrConfidence,
                    PageNumber = line.PageNumber,
                    Source = source,
                    LocationMetadata = JsonSerializer.Serialize(new LocationMetadata
                    {
                        PageNumber = line.PageNumber, X = x, Y = y, Width = w, Height = h, PageWidth = page.Width, PageHeight = page.Height,
                    }),
                });
                added++;
            }
        }

        return added;
    }

    /// <summary>
    /// OCR can read a label and its value far to the right as two lines ("Total Claimed:" and "$12,450.00"). A line that is only a label ending
    /// in a colon is joined with the nearest line to its right whose middle is level with it.
    /// </summary>
    private static List<OcrTextLine> JoinSplitLabels(IReadOnlyList<OcrTextLine> lines)
    {
        var result = new List<OcrTextLine>();
        var used = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (used.Contains(i)) continue;
            var line = lines[i];
            var text = line.Text.Trim();
            if (text.EndsWith(':') && text.Count(c => c == ':') == 1)
            {
                var middle = line.Y + (line.Height / 2);
                var partner = Enumerable.Range(0, lines.Count)
                    .Where(j => j != i && !used.Contains(j) && lines[j].PageNumber == line.PageNumber && lines[j].X >= line.X + line.Width
                        && middle >= lines[j].Y && middle <= lines[j].Y + lines[j].Height && !lines[j].Text.Contains(':'))
                    .OrderBy(j => lines[j].X)
                    .Cast<int?>()
                    .FirstOrDefault();
                if (partner is { } p)
                {
                    used.Add(p);
                    var other = lines[p];
                    var right = Math.Max(line.X + line.Width, other.X + other.Width);
                    var top = Math.Min(line.Y, other.Y);
                    var bottom = Math.Max(line.Y + line.Height, other.Y + other.Height);
                    result.Add(line with { Text = $"{text} {other.Text.Trim()}", Width = right - line.X, Y = top, Height = bottom - top });
                    continue;
                }
            }

            result.Add(line);
        }

        return result;
    }

    private static IEnumerable<(string Name, string Value)> Pairs(string text)
    {
        var pairs = SyncfusionLayoutFieldExtractor.ReadLinePairs([text]);
        if (pairs.Count > 0)
        {
            return pairs;
        }

        var match = LabelAmount.Match(text.Trim());
        if (!match.Success)
        {
            return [];
        }

        var label = match.Groups["label"].Value.Trim();
        var normalized = label.Length == 0 ? label : char.ToUpperInvariant(label[0]) + label[1..].ToLowerInvariant();
        return [(normalized, match.Groups["value"].Value.Trim())];
    }

    /// <summary>True when the OCR line lies mostly (over a quarter of its area) inside a box the extractor already reported.</summary>
    private static bool Covers(LocationMetadata box, decimal x, decimal y, decimal w, decimal h)
    {
        if (w <= 0 || h <= 0)
        {
            return true;
        }

        var ix = Math.Min(box.X + box.Width, x + w) - Math.Max(box.X, x);
        var iy = Math.Min(box.Y + box.Height, y + h) - Math.Max(box.Y, y);
        return ix > 0 && iy > 0 && ix * iy > 0.25m * w * h;
    }

    private static LocationMetadata? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LocationMetadata>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Key(string? text) => string.Concat((text ?? string.Empty).Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
