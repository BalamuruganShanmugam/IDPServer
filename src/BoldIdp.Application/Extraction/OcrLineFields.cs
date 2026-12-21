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
                        PageNumber = line.PageNumber,
                        X = x,
                        Y = y,
                        Width = w,
                        Height = h,
                        PageWidth = page.Width,
                        PageHeight = page.Height,
                    }),
                });
                added++;
            }
        }

        return added;
    }

    /// <summary>
    /// The extractor can cut the start off a label ("TOTAL DUE" read as "L DUE", invoice_01.png), so it no longer matches the schema. For a
    /// field outside a table, the OCR line level with its value box that holds the same value is read: when the words before the value end
    /// with the field's label and are longer, they are the full label and the field is renamed. Returns how many fields were renamed.
    /// </summary>
    /// <param name="allowGaps">
    /// Also accept a full label that holds the field's label as letters in order from its first letter ("PO T" in "PO TOTAL"): the extractor can
    /// cut a word in the middle. Used only with the one-block OCR reading, for labels that <see cref="LooksCut"/>.
    /// </param>
    public static int RepairCutLabels(List<ExtractedField> fields, IReadOnlyList<OcrTextLine>? lines, IReadOnlyDictionary<int, (decimal Width, decimal Height)> pageSizes, bool allowGaps = false)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(pageSizes);
        if (lines is null || lines.Count == 0)
        {
            return 0;
        }

        var repaired = 0;
        foreach (var field in fields)
        {
            if (field.TableId is not null || field.PageNumber is not { } pageNumber || Read(field.LocationMetadata) is not { } box || !pageSizes.TryGetValue(pageNumber, out var page))
            {
                continue;
            }

            var name = Key(field.Name);
            var value = field.Value.Trim();
            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }

            var middle = box.Y + (box.Height / 2);
            foreach (var line in lines)
            {
                if (line.PageNumber != pageNumber || line.ImageWidth is not > 0m || line.ImageHeight is not > 0m)
                {
                    continue;
                }

                var sy = page.Height / line.ImageHeight.Value;
                if (middle < line.Y * sy || middle > (line.Y + line.Height) * sy)
                {
                    continue;
                }

                var at = line.Text.IndexOf(value, StringComparison.OrdinalIgnoreCase);
                if (at <= 0)
                {
                    continue;
                }

                var label = line.Text[..at].Trim().TrimEnd(':').Trim();
                var full = Key(label);
                var completes = full.EndsWith(name, StringComparison.Ordinal) || (allowGaps && full[0] == name[0] && InOrder(name, full));
                // A colon inside the text means an earlier "Label: value" pair shares the line; that pair's label is not part of this one.
                // A cut takes letters off a word, never whole words: "Acme Corporation Date" (the line above the label, joined by the OCR) is not "Date".
                var sameWords = label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == field.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (label.Length > 40 || label.Contains(':') || label.Any(char.IsDigit) || full.Length <= name.Length || !completes || !sameWords)
                {
                    continue;
                }

                field.Name = char.ToUpperInvariant(label[0]) + label[1..].ToLowerInvariant();
                repaired++;
                break;
            }
        }

        return repaired;
    }

    /// <summary>
    /// A label the extractor probably cut short: outside a table, ending in a single letter ("PO T" for "PO TOTAL", "L DUE" is caught by the
    /// normal repair).
    /// </summary>
    public static bool LooksCut(ExtractedField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.TableId is not null || string.IsNullOrWhiteSpace(field.Name) || string.IsNullOrWhiteSpace(field.Value))
        {
            return false;
        }

        var words = field.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && ((words[^1].Length == 1 && char.IsLetter(words[^1][0])) || (words[0].Length == 1 && char.IsLetter(words[0][0])));
    }

    /// <summary>
    /// Puts lines from a second OCR reading on the same scale as the first. The one-block reading placed every line 4.8% too far right and down
    /// (purchase_order_03: "Tax: $1,874.60" at 1258, 867 instead of 1200, 827), so its highlights landed a row low. Lines both readings read
    /// the same way (8 or more characters) are paired, and the median ratio of their centres scales the second reading. Fewer than three pairs,
    /// or ratios that disagree by more than 2%, leave the lines unchanged.
    /// </summary>
    public static IReadOnlyList<OcrTextLine> AlignTo(IReadOnlyList<OcrTextLine> lines, IReadOnlyList<OcrTextLine>? reference)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (reference is null || reference.Count == 0 || lines.Count == 0)
        {
            return lines;
        }

        var pairs = new List<(decimal Rx, decimal Ry)>();
        foreach (var line in lines)
        {
            var key = Key(line.Text);
            if (key.Length < 8)
            {
                continue;
            }

            var same = reference.Where(r => r.PageNumber == line.PageNumber && Key(r.Text) == key).ToList();
            if (same.Count != 1)
            {
                continue;
            }

            var cx = line.X + (line.Width / 2);
            var cy = line.Y + (line.Height / 2);
            if (cx < 50m || cy < 50m)
            {
                continue;
            }

            pairs.Add(((same[0].X + (same[0].Width / 2)) / cx, (same[0].Y + (same[0].Height / 2)) / cy));
        }

        if (pairs.Count < 3)
        {
            return lines;
        }

        var rx = Median(pairs.Select(p => p.Rx));
        var ry = Median(pairs.Select(p => p.Ry));
        var agree = pairs.Count(p => Math.Abs(p.Rx - rx) <= 0.02m * rx && Math.Abs(p.Ry - ry) <= 0.02m * ry);
        if (agree * 2 < pairs.Count || (Math.Abs(rx - 1m) < 0.005m && Math.Abs(ry - 1m) < 0.005m))
        {
            return lines;
        }

        return lines.Select(l => l with
        {
            ImageWidth = reference.FirstOrDefault(r => r.PageNumber == l.PageNumber)?.ImageWidth ?? l.ImageWidth,
            ImageHeight = reference.FirstOrDefault(r => r.PageNumber == l.PageNumber)?.ImageHeight ?? l.ImageHeight,
            X = l.X * rx,
            Y = l.Y * ry,
            Width = l.Width * rx,
            Height = l.Height * ry,
            Words = l.Words?.Select(w => w with { X = w.X * rx, Y = w.Y * ry, Width = w.Width * rx, Height = w.Height * ry }).ToList(),
        }).ToList();

        static decimal Median(IEnumerable<decimal> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }
    }

    /// <summary>True when a table has a column named by one letter, the rest of a header the extractor cut ("L" for "TOTAL").</summary>
    public static bool HasCutColumn(IEnumerable<ExtractedField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return fields.Any(f => f.TableId is not null && IsCutName(f.Name));
    }

    /// <summary>
    /// Completes column names the extractor cut to one letter (purchase_order_01: the header "TOTAL", white on a dark band, came back as "L").
    /// An OCR line that reads as the table's header, word for word, with one word where each cut name is, gives the full names: the word in
    /// the cut name's place is taken when it ends with, or starts with, that letter. Every field of that column is renamed. Returns how many
    /// columns were completed.
    /// </summary>
    public static int RepairCutColumns(List<ExtractedField> fields, IReadOnlyList<OcrTextLine>? lines)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (lines is null || lines.Count == 0)
        {
            return 0;
        }

        var repaired = 0;
        foreach (var table in fields.Where(f => f.TableId is not null).GroupBy(f => f.TableId).ToList())
        {
            var columns = table.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!columns.Any(IsCutName))
            {
                continue;
            }

            // The header as words: a cut name stands for exactly one word, any other name for its own words.
            var expected = new List<(string Key, int Column)>();
            for (var c = 0; c < columns.Count; c++)
            {
                if (IsCutName(columns[c]))
                {
                    expected.Add((string.Empty, c));
                }
                else
                {
                    expected.AddRange(columns[c].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => (Key(w), c)));
                }
            }

            foreach (var line in lines)
            {
                var words = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length != expected.Count || expected.Where((e, i) => e.Key.Length > 0 && Key(words[i]) != e.Key).Any())
                {
                    continue;
                }

                var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < words.Length; i++)
                {
                    if (expected[i].Key.Length > 0)
                    {
                        continue;
                    }

                    var cut = Key(columns[expected[i].Column]);
                    var word = Key(words[i]);
                    if (word.Length > 1 && !word.Any(char.IsDigit) && (word.EndsWith(cut, StringComparison.Ordinal) || word[0] == cut[0]))
                    {
                        renames[columns[expected[i].Column]] = char.ToUpperInvariant(words[i][0]) + words[i][1..].ToLowerInvariant();
                    }
                }

                foreach (var field in table)
                {
                    if (renames.TryGetValue(field.Name, out var full))
                    {
                        field.Name = full;
                    }
                }

                repaired += renames.Count;
                break;
            }
        }

        return repaired;
    }

    private static bool IsCutName(string? name) => name?.Trim() is { Length: 1 } n && char.IsLetter(n[0]);

    /// <summary>True when every letter of <paramref name="part"/> appears in <paramref name="whole"/> in the same order.</summary>
    private static bool InOrder(string part, string whole)
    {
        var at = 0;
        foreach (var c in whole)
        {
            if (at < part.Length && part[at] == c)
            {
                at++;
            }
        }

        return at == part.Length;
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
