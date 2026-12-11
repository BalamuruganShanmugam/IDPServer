using System.Globalization;
using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Application.Extraction;

public interface ISyncfusionLayoutFieldExtractor
{
    bool CanExtract(JsonElement root);

    IReadOnlyCollection<ExtractedField> Extract(JsonElement root, string source);
}

public sealed class SyncfusionLayoutFieldExtractor : ISyncfusionLayoutFieldExtractor
{
    public bool CanExtract(JsonElement root) => IsSyncfusionLayoutPayload(root);

    /// <summary>Margin objects carry running page text; a field they repeat on every page is one observation, not many.</summary>
    private static readonly string[] MarginTypes = ["Header", "Footer"];

    public IReadOnlyCollection<ExtractedField> Extract(JsonElement root, string source)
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
            foreach (var pageObject in pageObjects.EnumerateArray())
            {
                if (IsTable(pageObject))
                {
                    pageHasTable = true;
                    ReadTable(pageObject, pageNumber, pageWidth, pageHeight, source, pageFields);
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
                if (!IsMargin(pageObject))
                {
                    bodyBlocks.Add((bounds?[1] ?? decimal.MaxValue, bounds?[0] ?? decimal.MaxValue, bodyBlocks.Count, SplitText(text).ToArray(), confidence, serializedLocation));
                }

                var producedField = false;
                foreach (var (fieldName, fieldValue) in ReadPairs(SplitText(text).ToList()))
                {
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


                if (!producedField && bounds is not null && IsPlainText(pageObject) && !text.Contains('\n') && !text.Contains('\r'))
                {
                    colonLess.Add((text.Trim(), bounds, confidence));
                }
            }

            pageFields.AddRange(PairSplitLabels(colonLess, pageNumber, pageWidth, pageHeight, source));
            pageFields.AddRange(ReadTextLines(bodyBlocks, !pageHasTable, pageNumber, source, pageFields));

            fields.AddRange(pageFields);
        }

        return fields;
    }

    /// <summary>
    /// The label/value pairs of one text object, in line order: a column of labels with its column of values (see <see cref="LabelColumnReader"/>,
    /// e.g. a passport), then every remaining "Label: value" line.
    /// </summary>
    /// <summary>The label/value pairs in plain text lines, read exactly as the lines of an extracted text object (used for OCR lines).</summary>
    public static IReadOnlyList<(string Name, string Value)> ReadLinePairs(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return ReadPairs(lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList());
    }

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

        for (var i = 0; i < lines.Count; i++)
        {
            if (columns.ConsumedLines.Contains(i))
            {
                continue;
            }

            // Boxes side by side on one line ("SSN: 456-78-9123 Employer: TechCore Solutions") are separate pairs.
            foreach (var segment in InlinePairSplitter.Split(lines[i]))
            {
                if (TryExtractField(segment, out var name, out var value))
                {
                    pairs.Add((i, name, value));
                }
            }
        }

        return pairs.OrderBy(p => p.Line).Select(p => (p.Name, p.Value)).ToList();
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
                var block = ordered[origin[line]];
                for (var c = 0; c < labels.Count && c < cells.Count; c++)
                {
                    if (string.IsNullOrWhiteSpace(labels[c]) || string.IsNullOrWhiteSpace(cells[c]))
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
    /// Object types that never carry a "Label: value" line: pictures, barcodes, form controls and page numbers (<c>Number</c>, e.g. "page 1 of 2").
    /// Tables are read separately.
    /// </summary>
    private static readonly string[] NonTextTypes = ["Image", "Barcode", "Table", "Number", "Checkbox", "RadioButton", "Signature", "TextArea"];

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
    private static readonly string[] NotPairableTypes = [.. MarginTypes, "Paragraph title"];

    private void ReadTable(JsonElement table, int pageNumber, decimal? pageWidth, decimal? pageHeight, string source, List<ExtractedField> into)
    {
        var confidence = ResolveConfidence(table);
        // REQ-3: the grid cells of this table share an id, so schema matching compares their headers with one table's columns.
        var tableId = Guid.NewGuid().ToString("N")[..12];
        foreach (var field in LayoutTableReader.Read(table, TryPair, NormalizeLabel))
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
                TableId = field.Shape == LayoutTableReader.GridShape ? tableId : null
            });
        }
    }

    private static (string Name, string Value)? TryPair(string label, string value)
    {
        if (value.Length == 0)
        {
            return TryExtractField(label, out var name, out var parsed) ? (name, parsed) : null;
        }

        var cleanName = NormalizeLabel(label.TrimEnd().TrimEnd(':'));
        var cleanValue = NormalizeValue(value);
        return IsNoise(cleanName, cleanValue) ? null : (cleanName, cleanValue);
    }

    /// <summary>Body text that can be half of a label/value pair split over two objects: any text-bearing object except margins, headings and page numbers.</summary>
    private static bool IsPlainText(JsonElement pageObject) =>
        IsTextBearingObject(pageObject)
        && TryGetStringProperty(pageObject, out var type, "Type", "type")
        && !NotPairableTypes.Any(t => string.Equals(type, t, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Some documents give a label and its value as two separate text objects on one line ("Merchant" ... "Fresh Mart"), and the extractor may list the
    /// value first. A line with exactly two such objects is a pair: the left one is the label, the right one the value. Lines with three or more
    /// objects are table-like rows and are left to the table reader, so a row of column titles is never read as pairs. Only plain body text is
    /// paired (not footers, headings or page numbers), and order is by position, so the result does not depend on the listing order.
    /// </summary>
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
            if (line.Count != 2 || !line[0].Text.Any(char.IsLetter) || line[0].Text.Any(char.IsDigit) || line[0].Text.Length > 40)
            {
                continue;
            }

            if (TryPair(line[0].Text, line[1].Text) is not { } pair)
            {
                continue;
            }

            var vb = line[1].Bounds;
            var location = new LocationMetadata { PageNumber = pageNumber, X = vb[0], Y = vb[1], Width = vb[2], Height = vb[3], PageWidth = pageWidth, PageHeight = pageHeight };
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

    private static IEnumerable<string> SplitText(string text)
    {
        return text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line));
    }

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

        if (IsNoise(name, value))
        {
            return false;
        }

        fieldName = name;
        fieldValue = value;
        return true;
    }

    private static readonly System.Text.RegularExpressions.Regex TrailingLabel = new(
        @"\s+\p{L}[\p{L} .&/#-]{0,30}:$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Removes a label with no value of its own that a side-by-side box glued onto the end of a value: on a scan, "PO Number: PO-2024-56789"
    /// and the "BILL TO:" heading of the next box read as one line, "PO-2024-56789 BILL TO:". The value is kept as is if nothing would remain.
    /// </summary>
    private static string StripTrailingLabel(string value)
    {
        var stripped = TrailingLabel.Replace(value, string.Empty).TrimEnd();
        return stripped.Length > 0 ? stripped : value;
    }

    private static bool IsNoise(string fieldName, string fieldValue)
    {
        if (string.IsNullOrWhiteSpace(fieldName) || string.IsNullOrWhiteSpace(fieldValue))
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

    private static string NormalizeLabel(string value)
    {
        var trimmed = NormalizeWhitespace(value).Trim(' ', '-', '.', '\t');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        var cleaned = trimmed.Replace('_', ' ');
        return char.ToUpperInvariant(cleaned[0]) + cleaned[1..].ToLowerInvariant();
    }

    private static string NormalizeValue(string value)
    {
        return NormalizeWhitespace(value).Trim();
    }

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
