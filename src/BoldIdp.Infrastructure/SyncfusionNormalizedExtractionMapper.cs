using System.Text;
using System.Text.Json;
using BoldIdp.Domain;

namespace BoldIdp.Infrastructure;

/// <summary>
/// Maps raw Syncfusion <c>ExtractDataAsJson</c> output into the provider-independent <see cref="NormalizedExtractionResult"/> (FR-4B).
/// This is the only place that reads the raw JSON shape. Null, empty or malformed input yields the empty model and never throws.
/// Fields come from the existing field extraction, so the legacy and normalized views always agree.
/// </summary>
public static class SyncfusionNormalizedExtractionMapper
{
    public static NormalizedExtractionResult Map(string? rawJson, IEnumerable<ExtractedField>? fields, string providerName, string? modelName)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return NormalizedExtractionResult.Empty;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            var text = new StringBuilder();
            var tables = new List<NormalizedTable>();
            var pageCount = 0;
            var objects = new List<NormalizedPageObject>();
            var formFields = new List<NormalizedFormField>();
            var barcodes = new List<NormalizedBarcode>();
            var pageInfos = new List<NormalizedPageInfo>();

            if (root.ValueKind == JsonValueKind.Object && Prop(root, "Pages") is { ValueKind: JsonValueKind.Array } pages)
            {
                foreach (var page in pages.EnumerateArray())
                {
                    pageCount++;
                    if (page.ValueKind != JsonValueKind.Object) continue;
                    var pageNumber = Prop(page, "PageNumber") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var pn) ? pn : pageCount;

                    pageInfos.Add(new NormalizedPageInfo(pageNumber, Num(page, "Width"), Num(page, "Height")));
                    ReadFormObjects(page, pageNumber, formFields);
                    ReadBarcodes(page, pageNumber, barcodes);

                    if (Prop(page, "PageObjects") is not { ValueKind: JsonValueKind.Array } pageObjects) continue;
                    foreach (var obj in pageObjects.EnumerateArray())
                    {
                        if (obj.ValueKind != JsonValueKind.Object) continue;
                        var type = Str(obj, "Type");
                        if (string.Equals(type, "Table", StringComparison.OrdinalIgnoreCase))
                        {
                            var table = ReadTable(obj, pageNumber);
                            if (table is not null) tables.Add(table);
                            continue;
                        }

                        if (string.Equals(type, "Barcode", StringComparison.OrdinalIgnoreCase))
                        {
                            barcodes.Add(ToBarcode(obj, pageNumber));
                            continue;
                        }

                        var t = ContentText(obj);
                        var isText = string.Equals(type, "Text", StringComparison.OrdinalIgnoreCase);
                        if (!isText) objects.Add(ToPageObject(obj, type ?? string.Empty, pageNumber, t));

                        // Body text: Text plus any other text-bearing object (Chart, Number, ...) except
                        // Header/Footer (kept separate) and Image (binary Data is never copied).
                        var isMargin = string.Equals(type, "Header", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(type, "Footer", StringComparison.OrdinalIgnoreCase);
                        var isImage = string.Equals(type, "Image", StringComparison.OrdinalIgnoreCase);
                        if (!isMargin && !isImage && !string.IsNullOrWhiteSpace(t))
                        {
                            if (text.Length > 0) text.Append('\n');
                            text.Append(t);
                        }
                    }
                }
            }

            return new NormalizedExtractionResult(
                text.ToString(),
                (fields ?? []).Select(ToField),
                tables,
                ReadEntities(root),
                new NormalizedMetadata(providerName, modelName, pageCount, null),
                objects, formFields, barcodes, pageInfos);
        }
        catch (JsonException)
        {
            return NormalizedExtractionResult.Empty;
        }
    }

    /// <summary>Normalizes the OCR/text fallback path, where no provider JSON exists.</summary>
    public static NormalizedExtractionResult FromText(string? text, IEnumerable<ExtractedField>? fields, string providerName, string? modelName) =>
        new(text, (fields ?? []).Select(ToField), null, null, new NormalizedMetadata(providerName, modelName, 0, null));

    private static readonly string[] FormKinds = ["TextArea", "Checkbox", "RadioButton", "Signature"];

    private static void ReadFormObjects(JsonElement page, int pageNumber, List<NormalizedFormField> into)
    {
        if (Prop(page, "FormObjects") is not { ValueKind: JsonValueKind.Array } forms) return;
        foreach (var f in forms.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object) continue;
            string kind;
            if (Prop(f, "Type") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var code))
                kind = code >= 0 && code < FormKinds.Length ? FormKinds[code] : code.ToString(System.Globalization.CultureInfo.InvariantCulture);
            else kind = Str(f, "Type") ?? string.Empty;

            IReadOnlyList<double> bounds = Bounds(f);
            if (bounds.Count == 0 && Num(f, "X") is { } x && Num(f, "Y") is { } y)
                bounds = [x, y, Num(f, "Width") ?? 0, Num(f, "Height") ?? 0];
            into.Add(new NormalizedFormField(kind, pageNumber, bounds, Conf(f)));
        }
    }

    private static void ReadBarcodes(JsonElement page, int pageNumber, List<NormalizedBarcode> into)
    {
        if (Prop(page, "BarcodeObjects") is not { ValueKind: JsonValueKind.Array } items) return;
        foreach (var b in items.EnumerateArray())
            if (b.ValueKind == JsonValueKind.Object) into.Add(ToBarcode(b, pageNumber));
    }

    private static NormalizedBarcode ToBarcode(JsonElement b, int pageNumber) =>
        new(Str(b, "BarcodeType"), ContentText(b), pageNumber, Bounds(b), Conf(b));

    private static NormalizedPageObject ToPageObject(JsonElement obj, string type, int pageNumber, string text)
    {
        string? font = null; double? size = null; int? style = null;
        if (Prop(obj, "Content") is { ValueKind: JsonValueKind.Object } content && Prop(content, "Style") is { ValueKind: JsonValueKind.Object } st)
        {
            font = Str(st, "FontName");
            size = Num(st, "FontSize");
            if (Prop(st, "FontStyle") is { ValueKind: JsonValueKind.Number } fs && fs.TryGetInt32(out var fi)) style = fi;
        }
        return new NormalizedPageObject(type, pageNumber, text, Bounds(obj), Conf(obj), font, size, style);
    }

    private static IReadOnlyList<double> Bounds(JsonElement element)
    {
        if (Prop(element, "Bounds") is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<double>();
        foreach (var v in arr.EnumerateArray())
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) list.Add(d);
        return list;
    }

    private static decimal? Conf(JsonElement element) =>
        Prop(element, "Confidence") is { ValueKind: JsonValueKind.Number } c && c.TryGetDecimal(out var d) ? d : null;

    private static double? Num(JsonElement element, string name) =>
        Prop(element, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) ? d : null;

    private static NormalizedField ToField(ExtractedField f)
    {
        var meta = new Dictionary<string, string> { ["source"] = f.Source ?? string.Empty };
        if (f.LocationMetadata is not null) meta["locationMetadata"] = f.LocationMetadata;
        if (f.ConfidenceSource is not null) meta["confidenceSource"] = f.ConfidenceSource;
        return new NormalizedField(f.Name, f.Value, f.Confidence, f.PageNumber, null, meta);
    }

    private static NormalizedTable? ReadTable(JsonElement table, int pageNumber)
    {
        if (Prop(table, "Rows") is not { ValueKind: JsonValueKind.Array } rows) return null;
        var result = new List<NormalizedTableRow>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Prop(row, "Cells") is not { ValueKind: JsonValueKind.Array } cells) continue;
            var list = new List<NormalizedTableCell>();
            var col = 0;
            foreach (var cell in cells.EnumerateArray())
            {
                if (cell.ValueKind != JsonValueKind.Object)
                {
                    list.Add(new NormalizedTableCell(cell.ToString(), col++));
                    continue;
                }
                var rect = Prop(cell, "Rect") is { ValueKind: JsonValueKind.Array } r
                    ? r.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => v.GetDouble()).ToArray()
                    : null;
                list.Add(new NormalizedTableCell(CellText(cell), col++, Int(cell, "RowSpan") ?? 1, Int(cell, "ColSpan") ?? 1,
                    Int(cell, "RowStart"), Int(cell, "ColStart"), rect));
            }
            result.Add(new NormalizedTableRow(list));
        }
        return result.Count == 0 ? null : new NormalizedTable(pageNumber, result);
    }

    // Cells carry text as Content.Value per the UG; older shapes use Content.Text, a Content array, or Text.
    private static string CellText(JsonElement cell) =>
        Prop(cell, "Content") is { ValueKind: JsonValueKind.Object } c && Str(c, "Value") is { } v ? v : ContentText(cell);

    private static int? Int(JsonElement element, string name) =>
        Prop(element, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;

    private static IEnumerable<NormalizedEntity> ReadEntities(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Prop(root, "Entities") is not { ValueKind: JsonValueKind.Array } items) yield break;
        foreach (var e in items.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var type = Str(e, "Type");
            var value = Str(e, "Value") ?? Str(e, "Text");
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(value)) continue;
            var confidence = Prop(e, "Confidence") is { ValueKind: JsonValueKind.Number } c && c.TryGetDecimal(out var d) ? d : 1m;
            yield return new NormalizedEntity(type, value, confidence);
        }
    }

    // Text of a page object or table cell: Content.Text, Text, or the joined text of a Content array.
    private static string ContentText(JsonElement element)
    {
        if (Prop(element, "Content") is { } content)
        {
            if (content.ValueKind == JsonValueKind.Object && (Str(content, "Text") ?? Str(content, "Value")) is { } t) return t;
            if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
            if (content.ValueKind == JsonValueKind.Array)
                return string.Join(" ", content.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(ContentText).Where(s => s.Length > 0));
        }
        return Str(element, "Text") ?? string.Empty;
    }

    private static JsonElement? Prop(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in element.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    private static string? Str(JsonElement element, string name) =>
        Prop(element, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
}
