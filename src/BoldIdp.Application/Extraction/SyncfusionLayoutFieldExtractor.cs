using System.Globalization;
using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

public interface ISyncfusionLayoutFieldExtractor
{
    bool CanExtract(JsonElement root);

    IReadOnlyCollection<ExtractedField> Extract(JsonElement root, string source, IReadOnlyList<OcrTextLine>? ocrLines = null);
}

public sealed class SyncfusionLayoutFieldExtractor : ISyncfusionLayoutFieldExtractor
{
    public bool CanExtract(JsonElement root) => IsSyncfusionLayoutPayload(root);

    /// <summary>Margin objects carry running page text; a field they repeat on every page is one observation, not many.</summary>
    private static readonly string[] MarginTypes = ["Header", "Footer"];

    public IReadOnlyCollection<ExtractedField> Extract(JsonElement root, string source, IReadOnlyList<OcrTextLine>? ocrLines = null)
    {
        if (!IsSyncfusionLayoutPayload(root))
        {
            return Array.Empty<ExtractedField>();
        }

        if (!root.TryGetProperty("Pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<ExtractedField>();
        }

        var fields = new List<ExtractedField>();
        var pageIndex = 0;

        foreach (var page in pages.EnumerateArray())
        {
            pageIndex++;
            var pageNumber = ResolvePageNumber(page, pageIndex);
            decimal? pageWidth = TryGetDecimalProperty(page, out var pw, "Width", "width") && pw > 0m ? pw : null;
            decimal? pageHeight = TryGetDecimalProperty(page, out var ph, "Height", "height") && ph > 0m ? ph : null;

            if (!TryGetArrayProperty(page, out var pageObjects, "PageObjects", "pageObjects"))
            {
                continue;
            }

            var pageFields = new List<ExtractedField>();
            var textObservations = new List<(string Name, string Value, decimal[] Bounds)>();
            var colonLess = new List<(string Text, decimal[] Bounds, decimal Confidence)>();
            // Body text blocks in page order, for item tables that came back as plain lines (scanned images); used only when the page has no Table object.
            var bodyBlocks = new List<(decimal Top, decimal Left, int Order, string[] Lines, decimal Confidence, string? Location)>();
            var pageHasTable = false;
            // Single-line objects that gave exactly one field, with that field's index: its value may wrap onto the line object below.
            var singleLineFields = new List<(int FieldIndex, decimal[] Bounds)>();
            foreach (var pageObject in pageObjects.EnumerateArray())
            {
                if (IsTable(pageObject))
                {
                    // A table that is one column of text lines with a list inside (a receipt) is read like text lines, not as a grid.
                    if (LayoutTableReader.TextLines(pageObject) is { } tableText && TextTableReader.Read(tableText).Count > 0)
                    {
                        var tableBounds = ReadBounds(pageObject);
                        var tableLocation = ResolveLocationMetadata(pageObject, pageNumber);
                        if (tableLocation is not null)
                        {
                            tableLocation.PageWidth = pageWidth;
                            tableLocation.PageHeight = pageHeight;
                        }

                        bodyBlocks.Add((tableBounds?[1] ?? decimal.MaxValue, tableBounds?[0] ?? decimal.MaxValue, bodyBlocks.Count, tableText, ResolveConfidence(pageObject), tableLocation is null ? null : JsonSerializer.Serialize(tableLocation)));
                        var fromCells = new List<ExtractedField>();
                        ReadTable(pageObject, pageNumber, pageWidth, pageHeight, source, fromCells, ocrLines);
                        // Its "Label: value" lines are fields; a "pair" whose label ends with its own value ("Noodles 11.98" = "11.98") is a list line, read above.
                        pageFields.AddRange(fromCells.Where(f => !f.Name.EndsWith(f.Value, StringComparison.OrdinalIgnoreCase)));
                        continue;
                    }

                    pageHasTable = true;
                    ReadTable(pageObject, pageNumber, pageWidth, pageHeight, source, pageFields, ocrLines);
                    continue;
                }

                if (!IsTextBearingObject(pageObject))
                {
                    continue;
                }

                var text = ReadTextContent(pageObject);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var bounds = ReadBounds(pageObject);
                var confidence = ResolveConfidence(pageObject);
                var locationMetadata = ResolveLocationMetadata(pageObject, pageNumber);
                if (locationMetadata is not null)
                {
                    locationMetadata.PageWidth = pageWidth;
                    locationMetadata.PageHeight = pageHeight;
                }

                var serializedLocation = locationMetadata is null ? null : JsonSerializer.Serialize(locationMetadata);
                if (!IsMargin(pageObject) && !IsNumberObject(pageObject))
                {
                    bodyBlocks.Add((bounds?[1] ?? decimal.MaxValue, bounds?[0] ?? decimal.MaxValue, bodyBlocks.Count, SplitText(text).ToArray(), confidence, serializedLocation));
                }

                var producedField = false;
                var firstField = pageFields.Count;
                var numberObject = IsNumberObject(pageObject);
                foreach (var (fieldName, fieldValue) in ReadPairs(SplitText(text).ToList()))
                {
                    // A page number ("Page: 1") is page furniture, not a field.
                    if (numberObject && PageNumberLabel.IsMatch(fieldName))
                    {
                        continue;
                    }

                    producedField = true;
                    // The extractor reports a line again inside any larger block that covers it. The same name and value at an overlapping position is one
                    // observation; the same name and value somewhere else on the page, or a different value, is a separate field and is kept.
                    if (bounds is not null)
                    {
                        if (textObservations.Any(o => string.Equals(o.Name, fieldName, StringComparison.OrdinalIgnoreCase) && o.Value == fieldValue && Overlaps(o.Bounds, bounds)))
                        {
                            continue;
                        }

                        textObservations.Add((fieldName, fieldValue, bounds));
                    }

                    pageFields.Add(new ExtractedField
                    {
                        Name = fieldName,
                        Value = fieldValue,
                        Confidence = confidence,
                        PageNumber = pageNumber,
                        Source = source,
                        LocationMetadata = locationMetadata is null ? null : JsonSerializer.Serialize(locationMetadata)
                    });
                }


                var singleLine = !text.Contains('\n') && !text.Contains('\r');
                if (!producedField && bounds is not null && IsPlainText(pageObject) && singleLine)
                {
                    colonLess.Add((text.Trim(), bounds, confidence));
                }
                else if (producedField && bounds is not null && singleLine && pageFields.Count == firstField + 1 && IsPlainText(pageObject))
                {
                    singleLineFields.Add((firstField, bounds));
                }
            }

            ContinueIntoLinesBelow(pageFields, singleLineFields, colonLess);
            pageFields.AddRange(StackedLabelReader.Read(colonLess, pageNumber, pageWidth, pageHeight, source, TryPair, out var stacked));
            colonLess.RemoveAll(c => stacked.Contains(c.Bounds));
            pageFields.AddRange(PairSplitLabels(colonLess, pageNumber, pageWidth, pageHeight, source));
            pageFields.AddRange(ReadTextLines(bodyBlocks, !pageFields.Any(f => f.TableId is not null), pageNumber, source, pageFields));

            fields.AddRange(SplitGluedValues(pageFields));
        }

        return fields;
    }

    /// <summary>
    /// The label/value pairs of plain text (OCR text when the extractor gave nothing), read exactly as the lines of one text object are: side-by-
    /// side boxes split, columns of labels paired with their values, wrapped values continued, blanks and label-only values left out.
    /// </summary>
    public static IReadOnlyList<(string Name, string Value)> ReadTextPairs(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : ReadPairs(SplitText(text).ToList());

    /// <summary>
    /// The label/value pairs in plain text lines (OCR lines), read exactly as the lines of an extracted text object, including the clean-up of
    /// fill-in lines ("Phone:______ Email:______" gives no field).
    /// </summary>
    public static IReadOnlyList<(string Name, string Value)> ReadLinePairs(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return ReadPairs(lines.SelectMany(SplitText).ToList());
    }

    /// <summary>
    /// The label/value pairs of one text object, in line order: a column of labels with its column of values (see <see cref="LabelColumnReader"/>,
    /// e.g. a passport), then every remaining "Label: value" line.
    /// </summary>
    private static List<(string Name, string Value)> ReadPairs(List<string> sourceLines)
    {
        var lines = SplitGluedLabels(sourceLines);
        var pairs = new List<(int Line, string Name, string Value)>();
        var columns = LabelColumnReader.Read(lines);
        var firstColumnLine = columns.ConsumedLines.Count > 0 ? columns.ConsumedLines.Min() : -1;
        foreach (var (label, value) in columns.Pairs)
        {
            if (TryPair(label, value) is { } pair)
            {
                pairs.Add((firstColumnLine, pair.Name, pair.Value));
            }
        }

        var continued = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (columns.ConsumedLines.Contains(i) || continued.Contains(i))
            {
                continue;
            }

            // Boxes side by side on one line ("SSN: 456-78-9123 Employer: TechCore Solutions") are separate pairs.
            var segments = InlinePairSplitter.Split(lines[i]);
            for (var s = 0; s < segments.Count; s++)
            {
                if (!TryExtractField(segments[s], out var name, out var value))
                {
                    continue;
                }

                // The last pair of a line can wrap onto the lines below ("DEPOSIT: A security deposit ... This" / "deposit shall be held ...").
                if (s == segments.Count - 1)
                {
                    for (var j = i + 1; j < lines.Count && j <= i + MaxContinuationLines && !columns.ConsumedLines.Contains(j) && IsContinuation(value, lines, j); j++)
                    {
                        value = NormalizeValue(value + " " + lines[j]);
                        continued.Add(j);
                    }
                }

                pairs.Add((i, name, value));
            }
        }

        return pairs.OrderBy(p => p.Line).Select(p => (p.Name, p.Value)).ToList();
    }

    /// <summary>Most lines a wrapped value is continued over.</summary>
    private const int MaxContinuationLines = 3;

    /// <summary>
    /// Whether <paramref name="lines"/>[<paramref name="index"/>] carries on the value above it. It does when it is not a "Label: value" line
    /// of its own, a capitalised heading, a total line or the start of an item table, and either the value ends mid-phrase (a comma, a hyphen,
    /// an ampersand: "45 Lake View Street," / "Bengaluru, Karnataka 560001") or the line starts in lower case after a value that does not end a
    /// sentence ("... prior to move-in. This" / "deposit shall be held ..."). A new line starting with a capital after a complete value is a
    /// new item and is left alone.
    /// </summary>
    private static bool IsDecorationNoise(string line)
    {
        // A printed rule of asterisks that OCR read as letters ("sk ok skokoR R Rk R R"): many tokens, most of them one or two characters.
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length >= 6 && tokens.Count(t => t.Length <= 2) * 2 >= tokens.Length;
    }

    private static bool IsContinuation(string value, IReadOnlyList<string> lines, int index)
    {
        var next = lines[index].Trim();
        if (next.Length == 0 || !next.Any(char.IsLetterOrDigit) || TryExtractField(next, out _, out _)
            || LayoutTableReader.FooterLabel.IsMatch(next) || TextTableReader.StartsTable(lines, index) || IsDecorationNoise(next))
        {
            return false;
        }

        var current = value.TrimEnd();
        if (current.Length == 0)
        {
            return false;
        }

        var last = current[^1];
        if (last is ',' or '-' or '&')
        {
            // A capitalised "Label:" alone is the next field's heading, not the rest of this value.
            return !(next.EndsWith(':') && char.IsUpper(next[0]));
        }

        return char.IsLower(next[0]) && last is not ('.' or '!' or '?' or ':' or ';');
    }

    /// <summary>
    /// On a scan two boxes side by side read as one line: "PO Number: PO-2024-56789 BILL TO:". The trailing label belongs to the next box and
    /// its value is on the lines below, so it is moved to a line of its own ("PO Number: PO-2024-56789", "BILL TO:").
    /// </summary>
    private static List<string> SplitGluedLabels(List<string> lines)
    {
        var result = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            var text = line.TrimEnd();
            var match = TrailingLabel.Match(text);
            var prefix = match.Success ? text[..match.Index] : string.Empty;
            var colon = prefix.IndexOf(':');
            if (match.Success && colon > 0 && prefix[(colon + 1)..].Trim().Length > 0)
            {
                result.Add(prefix.TrimEnd());
                result.Add(match.Value.Trim());
            }
            else
            {
                result.Add(line);
            }
        }

        return result;
    }

    private static bool IsMargin(JsonElement pageObject) =>
        TryGetStringProperty(pageObject, out var type, "Type", "type") && MarginTypes.Any(m => string.Equals(type, m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Item tables written as plain lines (see <see cref="TextTableReader"/>): each table gets its own id, and each row adds one field per column
    /// in row order, the same shape as a grid read from a <c>Table</c> object, so schema matching and the review rows treat them alike. Read only
    /// when the page has no <c>Table</c> object. Then colon-less "label  amount" lines outside those tables (see <see cref="AmountLineReader"/>).
    /// </summary>
    private static List<ExtractedField> ReadTextLines(List<(decimal Top, decimal Left, int Order, string[] Lines, decimal Confidence, string? Location)> blocks, bool readTables, int pageNumber, string source, List<ExtractedField> already)
    {
        var ordered = blocks.OrderBy(b => b.Top).ThenBy(b => b.Left).ThenBy(b => b.Order).ToList();
        var lines = new List<string>();
        var origin = new List<int>();
        for (var b = 0; b < ordered.Count; b++)
        {
            foreach (var line in ordered[b].Lines)
            {
                lines.Add(line);
                origin.Add(b);
            }
        }

        var result = new List<ExtractedField>();
        // The extractor can report the same lines again inside a larger block; the same table read twice is kept once.
        var seenTables = new HashSet<string>(StringComparer.Ordinal);
        var tableLines = new HashSet<int>();
        foreach (var table in readTables ? TextTableReader.Read(lines) : Array.Empty<TextTableReader.TextTable>())
        {
            tableLines.UnionWith(table.Rows.Select(r => r.Line));
            var signature = string.Join("\u0001", table.Columns) + "\u0002" + string.Join("\u0001", table.Rows.SelectMany(r => r.Cells));
            if (!seenTables.Add(signature))
            {
                continue;
            }

            var tableId = Guid.NewGuid().ToString("N")[..12];
            var labels = table.Columns.Select(NormalizeLabel).ToList();
            foreach (var (line, cells) in table.Rows)
            {
                if (!cells.Any(cell => NormalizeValue(cell).Length > 0))
                {
                    continue;
                }

                var block = ordered[origin[line]];
                for (var c = 0; c < labels.Count && c < cells.Count; c++)
                {
                    if (string.IsNullOrWhiteSpace(labels[c]))
                    {
                        continue;
                    }

                    result.Add(new ExtractedField
                    {
                        Name = labels[c],
                        Value = NormalizeValue(cells[c]),
                        Confidence = block.Confidence,
                        PageNumber = pageNumber,
                        Source = source,
                        LocationMetadata = block.Location,
                        TableId = tableId
                    });
                }
            }
        }

        // "Blueberry Muffin   $3.50": label and amount with no colon (see AmountLineReader). A pair another reader already gave, or the
        // same lines reported again inside a larger block, is kept once.
        var seen = new HashSet<string>(already.Select(f => f.Name.ToLowerInvariant() + "\u0001" + f.Value), StringComparer.Ordinal);
        foreach (var pair in AmountLineReader.Read(lines, origin, tableLines))
        {
            var name = NormalizeLabel(pair.Label);
            var value = NormalizeValue(pair.Amount);
            if (IsNoise(name, value) || !seen.Add(name.ToLowerInvariant() + "\u0001" + value))
            {
                continue;
            }

            var block = ordered[origin[pair.Line]];
            result.Add(new ExtractedField
            {
                Name = name,
                Value = value,
                Confidence = block.Confidence,
                PageNumber = pageNumber,
                Source = source,
                LocationMetadata = block.Location
            });
        }

        return result;
    }

    private static bool IsTable(JsonElement pageObject) =>
        TryGetStringProperty(pageObject, out var type, "Type", "type") && string.Equals(type, "Table", StringComparison.OrdinalIgnoreCase);

    /// <summary>

    /// Object types that never carry a "Label: value" line: pictures, barcodes, form controls, watermarks and page numbers (<c>Number</c>, e.g. "page 1 of 2").
    /// Tables are read separately.
    /// </summary>
    private static readonly string[] NonTextTypes = ["Image", "Barcode", "Table", "Number", "Checkbox", "RadioButton", "Signature", "TextArea"];


    /// <summary>Labels of a page number: "Page", "Pg", "Page No", "Page Number", "Sheet".</summary>
    private static readonly System.Text.RegularExpressions.Regex PageNumberLabel = new(@"^\s*(page|pg|sheet)(\s*(no\.?|number|#))?\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Page numbers and objects classed with them: read for "Label: value" lines only, a page number's own label excepted.</summary>
    private static bool IsNumberObject(JsonElement pageObject) =>
        TryGetStringProperty(pageObject, out var type, "Type", "type") && string.Equals(type, "Number", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Any object with text can carry a "Label: value" line. Real output uses <c>Text</c> for body lines, <c>Paragraph title</c> for headings and
    /// <c>Header</c>/<c>Footer</c> for margin text, but other types also carry body text: a bordered box on a scanned invoice
    /// ("Invoice #: ...", "Date: ...", "PO Number: ...") came back as a type outside that list and all of its fields were lost.
    /// This matches the normalized text used for classification, which already reads every text-bearing object except images.
    /// </summary>
    private static bool IsTextBearingObject(JsonElement pageObject)
    {
        if (!TryGetStringProperty(pageObject, out var type, "Type", "type"))
        {
            return false;
        }

        return !NonTextTypes.Any(t => string.Equals(type, t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Page furniture that is never half of a label/value pair split over two objects: margin text and headings.</summary>
    private static readonly string[] NotPairableTypes = [.. MarginTypes, "Paragraph title", "Number"];

    private void ReadTable(JsonElement table, int pageNumber, decimal? pageWidth, decimal? pageHeight, string source, List<ExtractedField> into, IReadOnlyList<OcrTextLine>? ocrLines)
    {
        var confidence = ResolveConfidence(table);
        // REQ-3: the grid cells of this table share an id, so schema matching compares their headers with one table's columns.
        var tableId = Guid.NewGuid().ToString("N")[..12];
        foreach (var field in LayoutTableReader.Read(table, TryPair, NormalizeLabel, OcrCellReader(ocrLines, pageNumber, pageWidth, pageHeight)))
        {
            var location = field.Rect is { } r
                ? new LocationMetadata { PageNumber = pageNumber, X = r[0], Y = r[1], Width = r[2], Height = r[3], PageWidth = pageWidth, PageHeight = pageHeight }
                : null;
            into.Add(new ExtractedField
            {
                Name = field.Name,
                Value = field.Value,
                Confidence = confidence,
                PageNumber = pageNumber,
                Source = source,
                LocationMetadata = location is null ? null : JsonSerializer.Serialize(location),
                TableId = field.Shape == LayoutTableReader.GridShape ? tableId : null,
                KeyValueTableId = field.Shape == LayoutTableReader.KeyValueShape ? tableId : null,
                LabelLocationMetadata = CellLocation(field.LabelRect, pageNumber, pageWidth, pageHeight),
                ValueLocationMetadata = CellLocation(field.ValueRect, pageNumber, pageWidth, pageHeight)
            });
        }
    }

    /// <summary>The text the OCR read inside a box of the extractor's page, one string per OCR line, for a table cell the extractor left empty.</summary>
    private static Func<decimal[], string[]>? OcrCellReader(IReadOnlyList<OcrTextLine>? ocrLines, int pageNumber, decimal? pageWidth, decimal? pageHeight)
    {
        if (ocrLines is null || pageWidth is not > 0m || pageHeight is not > 0m)
        {
            return null;
        }

        var pageLines = ocrLines.Where(l => l.PageNumber == pageNumber && l.Words is { Count: > 0 } && l.ImageWidth is > 0m && l.ImageHeight is > 0m).ToList();
        if (pageLines.Count == 0)
        {
            return null;
        }

        return rect => pageLines
            .Select(line =>
            {
                var sx = pageWidth.Value / line.ImageWidth!.Value;
                var sy = pageHeight.Value / line.ImageHeight!.Value;
                var words = line.Words!.Where(w =>
                {
                    var cx = (w.X + (w.Width / 2)) * sx;
                    var cy = (w.Y + (w.Height / 2)) * sy;
                    return cx >= rect[0] && cx <= rect[0] + rect[2] && cy >= rect[1] && cy <= rect[1] + rect[3];
                }).OrderBy(w => w.X);
                return (Top: line.Y * sy, Text: string.Join(' ', words.Select(w => w.Text)));
            })
            .Where(l => l.Text.Length > 0)
            .OrderBy(l => l.Top)
            .Select(l => l.Text)
            .ToArray();
    }

    private static string? CellLocation(decimal[]? r, int pageNumber, decimal? pageWidth, decimal? pageHeight) =>
        r is null ? null : JsonSerializer.Serialize(new LocationMetadata { PageNumber = pageNumber, X = r[0], Y = r[1], Width = r[2], Height = r[3], PageWidth = pageWidth, PageHeight = pageHeight });

    private static (string Name, string Value)? TryPair(string label, string value)
    {
        if (value.Length == 0)
        {
            return TryExtractField(label, out var name, out var parsed) ? (name, parsed) : null;
        }

        var cleanName = NormalizeLabel(label.TrimEnd().TrimEnd(':'));
        var cleanValue = NormalizeValue(value);
        var stripped = StripTrailingLabel(cleanValue);
        cleanValue = CheckBoxChoice.Match(stripped) is { Success: true } choice ? choice.Groups["choice"].Value : cleanValue;
        return IsNoise(cleanName, cleanValue) ? null : (cleanName, cleanValue);
    }

    /// <summary>Body text that can be half of a label/value pair split over two objects: any text-bearing object except margins, headings and page numbers.</summary>
    private static bool IsPlainText(JsonElement pageObject) =>
        IsTextBearingObject(pageObject)
        && TryGetStringProperty(pageObject, out var type, "Type", "type")
        && !NotPairableTypes.Any(t => string.Equals(type, t, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A value that wraps onto the next line when each line is its own text object ("DEPOSIT: A security deposit ... This" over "deposit shall
    /// be held ..."): the line object directly below (starting at the same left edge, about one line lower, of a similar size, and with no field
    /// of its own) is added to the value when <see cref="IsContinuation"/> says it carries the value on. Up to <see cref="MaxContinuationLines"/>
    /// lines; the highlight grows to cover them. The lines used are no longer paired as labels.
    /// </summary>
    private static void ContinueIntoLinesBelow(List<ExtractedField> pageFields, List<(int FieldIndex, decimal[] Bounds)> singleLineFields,
        List<(string Text, decimal[] Bounds, decimal Confidence)> colonLess)
    {
        foreach (var (fieldIndex, start) in singleLineFields)
        {
            var field = pageFields[fieldIndex];
            var box = start;
            for (var n = 0; n < MaxContinuationLines; n++)
            {
                var height = box[3] / (n + 1);
                var bottom = box[1] + box[3];
                var below = colonLess
                    .Where(c => Math.Abs(c.Bounds[0] - start[0]) <= height * 2
                                && c.Bounds[1] >= bottom - height * 0.3m && c.Bounds[1] <= bottom + height * 1.2m
                                && c.Bounds[3] <= height * 1.5m && c.Bounds[3] >= height * 0.6m)
                    .OrderBy(c => c.Bounds[1])
                    .FirstOrDefault();
                if (below.Text is null || !IsContinuation(field.Value, [field.Value, below.Text], 1))
                {
                    break;
                }

                field.Value = NormalizeValue(field.Value + " " + below.Text);
                colonLess.Remove(below);
                var left = Math.Min(box[0], below.Bounds[0]);
                var top = Math.Min(box[1], below.Bounds[1]);
                box = [left, top, Math.Max(box[0] + box[2], below.Bounds[0] + below.Bounds[2]) - left, Math.Max(box[1] + box[3], below.Bounds[1] + below.Bounds[3]) - top];
                if (field.LocationMetadata is not null && JsonSerializer.Deserialize<LocationMetadata>(field.LocationMetadata) is { } location)
                {
                    var right = Math.Max(location.X + location.Width, below.Bounds[0] + below.Bounds[2]);
                    var lower = Math.Max(location.Y + location.Height, below.Bounds[1] + below.Bounds[3]);
                    location.X = Math.Min(location.X, below.Bounds[0]);
                    location.Width = right - location.X;
                    location.Height = lower - location.Y;
                    field.LocationMetadata = JsonSerializer.Serialize(location);
                }
            }
        }
    }

    /// <summary>
    /// A value that still holds the next box's "Label: value" ("NDA-2024-7756 Effective Date: 11/15/2024"), whichever reader produced it: a
    /// table cell beside its label, a column of labels beside a column of values, or two objects on one line. Lines are split as they are read,
    /// but these readers take a value whole, so the next box's field was lost inside it. The value is cut before the label, and the label and
    /// its value become a field of their own with the same page, confidence and position (narrowed to its own words later). Grid cells are
    /// left alone. See <see cref="InlinePairSplitter"/> for what counts as a label.
    /// </summary>
    private static List<ExtractedField> SplitGluedValues(List<ExtractedField> fields)
    {
        var result = new List<ExtractedField>(fields.Count);
        foreach (var field in fields)
        {
            var segments = field.TableId is null && field.Value.Contains(':') ? InlinePairSplitter.Split("X: " + field.Value) : Array.Empty<string>();
            if (segments.Count < 2)
            {
                result.Add(field);
                continue;
            }

            var head = NormalizeValue(segments[0][2..]);
            if (!IsNoise(field.Name, head))
            {
                field.Value = head;
                result.Add(field);
            }

            foreach (var segment in segments.Skip(1))
            {
                if (TryExtractField(segment, out var name, out var value))
                {
                    result.Add(new ExtractedField
                    {
                        Name = name,
                        Value = value,
                        Confidence = field.Confidence,
                        PageNumber = field.PageNumber,
                        Source = field.Source,
                        LocationMetadata = field.LocationMetadata,
                        ConfidenceSource = field.ConfidenceSource
                    });
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Some documents give a label and its value as two separate text objects on one line ("Merchant" ... "Fresh Mart"), and the extractor may list the
    /// value first. A line with exactly two such objects is a pair: the left one is the label, the right one the value. Lines with three or more
    /// objects are table-like rows and are left to the table reader, so a row of column titles is never read as pairs. Only plain body text is
    /// paired (not footers, headings or page numbers), and order is by position, so the result does not depend on the listing order.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex Bracketed = new(@"\([^()]*\)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static List<ExtractedField> PairSplitLabels(List<(string Text, decimal[] Bounds, decimal Confidence)> texts, int pageNumber, decimal? pageWidth, decimal? pageHeight, string source)
    {
        var result = new List<ExtractedField>();
        var remaining = texts.OrderBy(t => t.Bounds[1]).ThenBy(t => t.Bounds[0]).ToList();
        while (remaining.Count > 0)
        {
            var first = remaining[0];
            var centre = first.Bounds[1] + first.Bounds[3] / 2;
            var line = remaining.Where(t => Math.Abs(t.Bounds[1] + t.Bounds[3] / 2 - centre) <= Math.Max(t.Bounds[3], first.Bounds[3]) / 2).OrderBy(t => t.Bounds[0]).ToList();
            remaining.RemoveAll(t => line.Contains(t));
            // A rate or unit in brackets is part of a label ("Tax (8%):", "Weight (kg):"); other digits mean the box is a value, not a label.
            var labelWords = Bracketed.Replace(line[0].Text, " ");
            // A box ending in a colon is another label, not a value: "Invoice to:" and "Order ID:" side by side are two labels with no value yet.
            if (line.Count != 2 || !labelWords.Any(char.IsLetter) || labelWords.Any(char.IsDigit) || line[0].Text.Length > 40 || line[1].Text.TrimEnd().EndsWith(':'))
            {
                continue;
            }

            if (TryPair(line[0].Text, line[1].Text) is not { } pair)
            {
                continue;
            }

            // The highlight covers the label and its value together.
            var lb = line[0].Bounds;
            var vb = line[1].Bounds;
            var left = Math.Min(lb[0], vb[0]);
            var top = Math.Min(lb[1], vb[1]);
            var location = new LocationMetadata
            {
                PageNumber = pageNumber,
                X = left,
                Y = top,
                Width = Math.Max(lb[0] + lb[2], vb[0] + vb[2]) - left,
                Height = Math.Max(lb[1] + lb[3], vb[1] + vb[3]) - top,
                PageWidth = pageWidth,
                PageHeight = pageHeight,
            };
            result.Add(new ExtractedField
            {
                Name = pair.Name,
                Value = pair.Value,
                Confidence = Math.Min(line[0].Confidence, line[1].Confidence),
                PageNumber = pageNumber,
                Source = source,
                LocationMetadata = JsonSerializer.Serialize(location)
            });
        }

        return result;
    }

    private static bool Overlaps(decimal[] a, decimal[] b) =>
        a[0] < b[0] + b[2] && b[0] < a[0] + a[2] && a[1] < b[1] + b[3] && b[1] < a[1] + a[3];

    private static decimal[]? ReadBounds(JsonElement pageObject)
    {
        if (!pageObject.TryGetProperty("Bounds", out var bounds) || bounds.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = bounds.EnumerateArray().Select(ReadDecimal).ToArray();
        return values.Length >= 4 ? values : null;
    }

    private static bool IsSyncfusionLayoutPayload(JsonElement root)
    {
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Pages", out _);
    }

    /// <summary>
    /// Text of a page object in every shape the extractor uses: <c>Content.Text</c>, <c>Content.Value</c>, <c>Content</c> as a string, a
    /// <c>Content</c> list of parts (one line each), or <c>Text</c> on the object. The same shapes the normalized text and the table reader accept.
    /// </summary>
    private static string? ReadTextContent(JsonElement pageObject)
    {
        if (TryGetProperty(pageObject, out var content, "Content", "content"))
        {
            var fromContent = ContentText(content);
            if (!string.IsNullOrWhiteSpace(fromContent))
            {
                return fromContent;
            }
        }

        if (TryGetStringProperty(pageObject, out var pageText, "Text", "text"))
        {
            return pageText;
        }

        return null;
    }

    private static string? ContentText(JsonElement content)
    {
        switch (content.ValueKind)
        {
            case JsonValueKind.String:
                return content.GetString();
            case JsonValueKind.Object:
                if (TryGetStringProperty(content, out var text, "Text", "text") && !string.IsNullOrWhiteSpace(text)) return text;
                if (TryGetStringProperty(content, out var value, "Value", "value") && !string.IsNullOrWhiteSpace(value)) return value;
                return TryGetProperty(content, out var nested, "Content", "content") ? ContentText(nested) : null;
            case JsonValueKind.Array:
                var parts = content.EnumerateArray().Select(ContentText).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                return parts.Count == 0 ? null : string.Join('\n', parts);
            default:
                return null;
        }
    }

    /// <summary>
    /// One line per page object for diagnosis: its type, text length and whether it produced a field, so an extraction that finds no fields
    /// shows which objects the engine returned. Text itself is not included.
    /// </summary>
    public static IReadOnlyList<string> DescribeObjects(JsonElement root)
    {
        var lines = new List<string>();
        if (!root.TryGetProperty("Pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        var pageIndex = 0;
        foreach (var page in pages.EnumerateArray())
        {
            pageIndex++;
            if (page.ValueKind != JsonValueKind.Object || !TryGetArrayProperty(page, out var pageObjects, "PageObjects", "pageObjects"))
            {
                continue;
            }

            foreach (var pageObject in pageObjects.EnumerateArray())
            {
                if (pageObject.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var type = TryGetStringProperty(pageObject, out var t, "Type", "type") ? t : "(none)";
                var text = IsTable(pageObject) ? null : ReadTextContent(pageObject);
                var read = IsTable(pageObject) ? "table" : IsTextBearingObject(pageObject) ? "read" : "skipped";
                lines.Add($"p{pageIndex}:{type}[{(text ?? string.Empty).Length} chars, {read}]");
            }
        }

        return lines;
    }

    /// <summary>Compact per-object summary (type, bounds, text) for debug logging of layout pairing issues.</summary>
    public static IReadOnlyList<string> DescribeObjectDetails(JsonElement root, int limit = 60)
    {
        var lines = new List<string>();
        if (!root.TryGetProperty("Pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        var pageIndex = 0;
        foreach (var page in pages.EnumerateArray())
        {
            pageIndex++;
            if (page.ValueKind != JsonValueKind.Object || !TryGetArrayProperty(page, out var pageObjects, "PageObjects", "pageObjects"))
            {
                continue;
            }

            foreach (var pageObject in pageObjects.EnumerateArray())
            {
                if (lines.Count >= limit) return lines;
                if (pageObject.ValueKind != JsonValueKind.Object) continue;

                var type = TryGetStringProperty(pageObject, out var t, "Type", "type") ? t : "(none)";
                var bounds = ReadBounds(pageObject);
                var rect = bounds is { Length: >= 4 } ? $"[{bounds[0]:0.#},{bounds[1]:0.#},{bounds[2]:0.#},{bounds[3]:0.#}]" : "[]";
                var text = IsTable(pageObject) ? "(table)" : (ReadTextContent(pageObject) ?? string.Empty).Replace("\r", "\\r").Replace("\n", "\\n");
                if (text.Length > 80) text = text[..80] + "...";
                lines.Add($"p{pageIndex}:{type}{rect}=\"{text}\"");
            }
        }

        return lines;
    }

    private static decimal ResolveConfidence(JsonElement pageObject)
    {
        if (TryGetDecimalProperty(pageObject, out var confidence, "Confidence", "confidence", "ConfidenceScore", "confidenceScore", "Score", "score"))
        {
            return confidence;
        }

        if (TryGetProperty(pageObject, out var content, "Content", "content") && content.ValueKind == JsonValueKind.Object)
        {
            if (TryGetDecimalProperty(content, out confidence, "Confidence", "confidence", "ConfidenceScore", "confidenceScore", "Score", "score"))
            {
                return confidence;
            }
        }

        return 1m;
    }

    private static LocationMetadata? ResolveLocationMetadata(JsonElement pageObject, int pageNumber)
    {
        if (TryReadLocationMetadata(pageObject, pageNumber, out var metadata))
        {
            return metadata;
        }

        if (TryGetProperty(pageObject, out var content, "Content", "content") && content.ValueKind == JsonValueKind.Object && TryReadLocationMetadata(content, pageNumber, out metadata))
        {
            return metadata;
        }

        return null;
    }

    private static bool TryReadLocationMetadata(JsonElement element, int pageNumber, out LocationMetadata locationMetadata)
    {
        if (TryReadBounds(element, out var x, out var y, out var width, out var height))
        {
            locationMetadata = new LocationMetadata
            {
                PageNumber = pageNumber,
                X = x,
                Y = y,
                Width = width,
                Height = height
            };

            return true;
        }

        locationMetadata = default!;
        return false;
    }

    private static bool TryReadBounds(JsonElement element, out decimal x, out decimal y, out decimal width, out decimal height)
    {
        if (TryReadBoundsValue(element, out x, out y, out width, out height, "Bounds", "bounds", "BoundingBox", "boundingBox", "Box", "box", "Location", "location"))
        {
            return true;
        }

        x = 0m;
        y = 0m;
        width = 0m;
        height = 0m;
        return false;
    }

    private static bool TryReadBoundsValue(JsonElement element, out decimal x, out decimal y, out decimal width, out decimal height, params string[] propertyNames)
    {
        foreach (var propertyName in propertyNames)
        {
            if (!element.TryGetProperty(propertyName, out var bounds))
            {
                continue;
            }

            if (bounds.ValueKind == JsonValueKind.Array)
            {
                var values = bounds.EnumerateArray().Select(ReadDecimal).ToArray();
                if (values.Length >= 4)
                {
                    x = values[0];
                    y = values[1];
                    width = values[2];
                    height = values[3];
                    return true;
                }
            }
            else if (bounds.ValueKind == JsonValueKind.Object)
            {
                if (TryGetDecimalProperty(bounds, out x, "X", "x") && TryGetDecimalProperty(bounds, out y, "Y", "y") && TryGetDecimalProperty(bounds, out width, "Width", "width") && TryGetDecimalProperty(bounds, out height, "Height", "height"))
                {
                    return true;
                }
            }
        }

        x = 0m;
        y = 0m;
        width = 0m;
        height = 0m;
        return false;
    }

    /// <summary>
    /// The lines of a text, trimmed. Fill-in lines of a form ("Phone:______ Email:______", "made on ___/___/____") become a space: they hold
    /// nothing, and left in they glue the next label onto a value. A single underscore ("user_id") is kept.
    /// </summary>
    private static IEnumerable<string> SplitText(string text)
    {
        return text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => FillInLine.Replace(line, " ").Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line));
    }

    private static readonly System.Text.RegularExpressions.Regex FillInLine = new("_{2,}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool TryExtractField(string text, out string fieldName, out string fieldValue)
    {
        fieldName = string.Empty;
        fieldValue = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var separatorIndex = text.IndexOf(':');
        if (separatorIndex <= 0 || separatorIndex >= text.Length - 1)
        {
            return false;
        }

        var name = NormalizeLabel(text[..separatorIndex]);
        var value = StripTrailingLabel(NormalizeValue(text[(separatorIndex + 1)..]));

        // "Phone: Email:" on a blank form: the only text after the label is the next label, so this field has no value.
        if (IsNoise(name, value) || IsOnlyLabel(value))
        {
            return false;
        }

        fieldName = name;
        fieldValue = CheckBoxChoice.Match(value) is { Success: true } choice ? choice.Groups["choice"].Value : value;
        return true;
    }

    /// <summary>
    /// A heading glued onto the end of a line: up to 31 characters of words that each start with a capital letter ("BILL TO:", "Ship To:",
    /// "Date of Birth:"; small joining words such as "of" and "to" allowed). A sentence that happens to end in a colon ("In case of emergency,
    /// please provide a contact:", "paid to the Landlord via:") is not a heading: it is part of the value, which a lowercase word shows.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex TrailingLabel = new(
        @"\s+(?=\S.{0,30}:$)\p{Lu}[\p{L}.&/#-]*(?:\s+(?:\p{Lu}[\p{L}.&/#-]*|of|to|and|for|&|/))*\s*:$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly System.Text.RegularExpressions.Regex LabelOnly = new(
        @"^\p{L}[\p{L} .&/#-]{0,30}:$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Removes a label with no value of its own that a side-by-side box glued onto the end of a value: on a scan, "PO Number: PO-2024-56789"
    /// and the "BILL TO:" heading of the next box read as one line, "PO-2024-56789 BILL TO:". The value is kept as is if nothing would remain.
    /// </summary>
    private static string StripTrailingLabel(string value)
    {
        // "Receipt No.: Date:" - the first label is blank and the next box's label ("Date:") is all that follows it, so there is no value.
        if (LabelOnly.IsMatch(value))
        {
            return string.Empty;
        }

        var stripped = TrailingLabel.Replace(value, string.Empty).TrimEnd();
        return stripped.Length > 0 ? stripped : value;
    }

    /// <summary>"Email:" alone: a short label ending in its colon, with nothing after it.</summary>
    private static bool IsOnlyLabel(string value)
    {
        var text = value.Trim();
        return text.Length >= 2 && text.EndsWith(':') && text.Count(c => c == ':') == 1 && text.Length <= 41 && text.Any(char.IsLetter);
    }

    /// <summary>
    /// A blank of a form that was not filled in: fill-in lines, date slashes and trailing punctuation only ("______", "___/___/____", "/ /",
    /// "____."), no letter or digit. A dash alone ("-", "—") is a written answer meaning "none" and is kept.
    /// </summary>
    private static bool IsBlank(string value) =>
        !value.Any(char.IsLetterOrDigit) && value.All(c => c is '_' or '/' or '.' or ',' or ';' or ':' || char.IsWhiteSpace(c));

    /// <summary>
    /// A printed caption under a blank line, not an entered value: wholly in parentheses and listing alternatives ("(Landlord / Solicitor /
    /// Manager / Trustee)"). A value that only starts with a bracket, such as a phone number "(303) 555-0147", is not matched.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex FormCaption = new(
        @"^\([^()]*\p{L}[^()]*/[^()]*\p{L}[^()]*\)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool IsNoise(string fieldName, string fieldValue)
    {
        if (string.IsNullOrWhiteSpace(fieldName) || string.IsNullOrWhiteSpace(fieldValue) || IsBlank(fieldValue) || FormCaption.IsMatch(fieldValue.Trim()))
        {
            return true;
        }

        if (fieldName.Length < 2 || fieldValue.Length < 1)
        {
            return true;
        }

        return fieldName.Equals("Text", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Paragraph", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Image", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Drawing", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Title", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Header", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals("Footer", StringComparison.OrdinalIgnoreCase)
            || fieldName.Equals(fieldValue, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly System.Text.RegularExpressions.Regex StrayMarks = new(
        @"^\s*(?:[\p{Ll}|\[\]\.,;:'`~]\s*)+(?=\p{Lu}\p{Ll})", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static string NormalizeLabel(string value)
    {
        // Marks the engine read from a border or an icon in front of a label ("i i Phone", "| ] Email"): lone lowercase letters or brackets before a capitalised word.
        var trimmed = StrayMarks.Replace(NormalizeWhitespace(value), string.Empty).Trim(' ', '-', '.', '\t');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        var cleaned = trimmed.Replace('_', ' ');
        return char.ToUpperInvariant(cleaned[0]) + cleaned[1..].ToLowerInvariant();
    }

    /// <summary>
    /// Printed text after an entered value that is not part of it: a defined-term caption ("Kevin Longman (the "Tenant")", which a scan cuts to
    /// "(the") or a date format hint ("06/01/2023 (mm/dd/yyyy)"). A caption that is all there is of a value is left to the noise rules.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex TrailingCaption = new(
        @"\s*\((?:the\s[^()]*|the|(?:[mdy]{1,4}[/.\-]){1,2}[mdy]{2,4})\)?\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// A line of check boxes ("Apartment O Single-family 0 Condominium O Townhome"): an empty box is read as "O" or "0" and the engine drops a
    /// ticked one, so the option that has no box in front of it is the one chosen. Needs at least two empty boxes between words.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex CheckBoxChoice = new(
        @"^(?<choice>\p{L}[\p{L}-]*(?:\s\p{L}[\p{L}-]*)?)(?:\s(?:[O0]{1,2}|\[\s?\]?)\s\p{L}[\p{L}-]*(?:\s\p{L}[\p{L}-]*)?)+(?:\s(?:[O01]+|\[\s?\]?))?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static string NormalizeValue(string value)
    {
        var cleaned = NormalizeWhitespace(PlaceholderRun.Replace(value, " ")).Trim();
        var withoutCaption = TrailingCaption.Replace(cleaned, string.Empty).TrimEnd();
        if (withoutCaption.Any(char.IsLetterOrDigit))
        {
            cleaned = withoutCaption;
        }

        return cleaned.Any(char.IsLetterOrDigit) ? cleaned : string.Empty;
    }

    // Blank lines in forms ("Lease Date: ________") are literal underscores/dashes/dots, not data.
    private static readonly System.Text.RegularExpressions.Regex PlaceholderRun = new(@"[_\-.]{3,}", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string NormalizeWhitespace(string value)
    {
        return string.Join(' ', value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static int ResolvePageNumber(JsonElement page, int fallbackPageNumber)
    {
        if (TryGetDecimalProperty(page, out var pageNumber, "PageNumber", "pageNumber", "Page", "page") && pageNumber > 0m)
        {
            return (int)Math.Round(pageNumber, 0, MidpointRounding.AwayFromZero);
        }

        return fallbackPageNumber;
    }

    private static bool TryGetArrayProperty(JsonElement element, out JsonElement array, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array)
            {
                return true;
            }
        }

        array = default;
        return false;
    }

    private static bool TryGetProperty(JsonElement element, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out value))
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetStringProperty(JsonElement element, out string? value, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
            {
                continue;
            }

            if (property.ValueKind == JsonValueKind.String)
            {
                value = property.GetString();
                return !string.IsNullOrWhiteSpace(value);
            }

            if (property.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                value = property.ToString();
                return !string.IsNullOrWhiteSpace(value);
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetDecimalProperty(JsonElement element, out decimal value, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
            {
                continue;
            }

            if (property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out value))
            {
                return true;
            }

            if (property.ValueKind == JsonValueKind.String && decimal.TryParse(property.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }

        value = 0m;
        return false;
    }

    private static decimal ReadDecimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var value))
        {
            return value;
        }

        if (element.ValueKind == JsonValueKind.String && decimal.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
        {
            return value;
        }

        return 0m;
    }
}

public sealed class LocationMetadata
{
    public int PageNumber { get; set; }

    public decimal X { get; set; }

    public decimal Y { get; set; }

    public decimal Width { get; set; }

    public decimal Height { get; set; }

    /// <summary>Page size (in the same unit as X, Y, Width and Height) reported by the extractor; null when it gave none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PageWidth { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PageHeight { get; set; }
}
