using System.Text.Json;
using System.Text.Json.Nodes;
using Syncfusion.Drawing;
using Syncfusion.PdfToImageConverter;

namespace BoldIdp.Infrastructure;

/// <summary>
/// A PDF whose pages are pictures (a scan or an image saved as PDF) but which also holds a little real text (a notice, a stamp) is read by the
/// data extractor from its text layer only: it finds the boxes on the page but every box comes back empty (Invoice.pdf: 9 empty text boxes,
/// an empty table, and only a "Created with a trial version" notice read). Such pages are drawn as images and read again, so the extractor
/// OCRs them as it does uploaded images; the boxes of the image read are scaled back to the PDF page's units, so highlights still match.
/// Pages that already have their text are never touched.
/// </summary>
public static class ScannedPdfPages
{
    /// <summary>Resolution the pages are drawn at for OCR (dots per inch); a PDF point is 1/72 inch.</summary>
    public const float RenderDpi = 200f;

    private static readonly HashSet<string> NonTextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Image", "Barcode", "QRCode", "Table", "Chart", "Checkbox", "CheckBox", "RadioButton", "Signature", "TextBox", "ComboBox", "ListBox",
    };

    private static readonly string[] BoxKeys = ["Bounds", "Rect"];

    public static bool IsPdf(byte[] bytes) =>
        bytes.Length >= 5 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D' && bytes[3] == (byte)'F' && bytes[4] == (byte)'-';

    /// <summary>
    /// Page numbers whose text boxes came back mostly empty: at least 3 boxes with text expected (text objects and table cells), and at least
    /// 60% of them empty. A page whose text was read (a normal PDF) has almost no empty boxes, so it is never listed.
    /// </summary>
    public static IReadOnlyList<int> BlankTextPages(string rawJson)
    {
        var result = new List<int>();
        if (JsonNode.Parse(rawJson) is not JsonObject root || root["Pages"] is not JsonArray pages)
        {
            return result;
        }

        var index = 0;
        foreach (var page in pages.OfType<JsonObject>())
        {
            index++;
            var (filled, empty) = CountTextBoxes(page);
            if (filled + empty >= 3 && empty >= 0.6 * (filled + empty))
            {
                result.Add(PageNumber(page, index));
            }
        }

        return result;
    }

    /// <summary>How many boxes that should hold text have text, and how many are empty.</summary>
    public static (int Filled, int Empty) CountTextBoxes(JsonObject page)
    {
        int filled = 0, empty = 0;
        if (page["PageObjects"] is not JsonArray objects)
        {
            return (0, 0);
        }

        foreach (var item in objects.OfType<JsonObject>())
        {
            var type = item["Type"]?.GetValueKind() == JsonValueKind.String ? item["Type"]!.GetValue<string>() : string.Empty;
            if (string.Equals(type, "Table", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var cell in (item["Rows"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().SelectMany(r => (r["Cells"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()))
                {
                    if (HasText(cell)) filled++; else empty++;
                }
            }
            else if (!NonTextTypes.Contains(type))
            {
                if (HasText(item)) filled++; else empty++;
            }
        }

        return (filled, empty);
    }

    /// <summary>
    /// The extractor output with the listed pages replaced by the reads of their images. <paramref name="pageReads"/> maps a page number to the
    /// extractor's JSON for that page's image; its boxes are scaled from the image read's page size to the PDF page's size. A page is replaced
    /// only when its image read has more text than the original page.
    /// </summary>
    public static string Merge(string rawJson, IReadOnlyDictionary<int, string> pageReads, out int replaced)
    {
        replaced = 0;
        if (JsonNode.Parse(rawJson) is not JsonObject root || root["Pages"] is not JsonArray pages)
        {
            return rawJson;
        }

        var index = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            index++;
            if (pages[i] is not JsonObject original)
            {
                continue;
            }

            var number = PageNumber(original, index);
            if (!pageReads.TryGetValue(number, out var read)
                || JsonNode.Parse(read) is not JsonObject readRoot
                || (readRoot["Pages"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() is not JsonObject imagePage)
            {
                continue;
            }

            if (CountTextBoxes(imagePage).Filled <= CountTextBoxes(original).Filled)
            {
                continue;
            }

            var width = Number(original["Width"]);
            var height = Number(original["Height"]);
            var imageWidth = Number(imagePage["Width"]);
            var imageHeight = Number(imagePage["Height"]);
            if (width <= 0 || height <= 0 || imageWidth <= 0 || imageHeight <= 0)
            {
                continue;
            }

            var copy = (JsonObject)imagePage.DeepClone();
            Scale(copy, width / imageWidth, height / imageHeight);
            copy["PageNumber"] = number;
            copy["Width"] = original["Width"]!.DeepClone();
            copy["Height"] = original["Height"]!.DeepClone();
            pages[i] = copy;
            replaced++;
        }

        return replaced == 0 ? rawJson : root.ToJsonString();
    }

    /// <summary>
    /// Draws the listed pages as PNG images at <see cref="RenderDpi"/> and reads each with <paramref name="readImage"/> (the extractor's JSON
    /// for one image). <paramref name="pageSizes"/> gives each page's size in PDF points. A page that cannot be drawn or read is left out.
    /// </summary>
    public static Dictionary<int, string> ReadAsImages(byte[] pdf, IReadOnlyList<int> pageNumbers, IReadOnlyDictionary<int, (float Width, float Height)> pageSizes, Func<Stream, string?> readImage, Action<int, Exception>? onError = null)
    {
        var reads = new Dictionary<int, string>();
        using var input = new MemoryStream(pdf, writable: false);
        using var call = SyncfusionStreamCleanup.Track();
        using var converter = new PdfToImageConverter();
        converter.Load(input);
        foreach (var number in pageNumbers)
        {
            if (number < 1 || number > converter.PageCount || !pageSizes.TryGetValue(number, out var size))
            {
                continue;
            }

            try
            {
                var scale = RenderDpi / 72f;
                using var image = converter.Convert(number - 1, new SizeF(size.Width * scale, size.Height * scale), keepAspectRatio: true, keepTransparency: false, isSkipAnnotations: false);
                if (image is null)
                {
                    continue;
                }

                image.Position = 0;
                var json = readImage(image);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    reads[number] = json;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                onError?.Invoke(number, ex);
            }
        }

        return reads;
    }

    /// <summary>Each page's size (PDF points) from the extractor output, by page number.</summary>
    public static Dictionary<int, (float Width, float Height)> PageSizes(string rawJson)
    {
        var sizes = new Dictionary<int, (float Width, float Height)>();
        if (JsonNode.Parse(rawJson) is not JsonObject root || root["Pages"] is not JsonArray pages)
        {
            return sizes;
        }

        var index = 0;
        foreach (var page in pages.OfType<JsonObject>())
        {
            index++;
            var width = Number(page["Width"]);
            var height = Number(page["Height"]);
            if (width > 0 && height > 0)
            {
                sizes[PageNumber(page, index)] = ((float)width, (float)height);
            }
        }

        return sizes;
    }

    private static void Scale(JsonNode? node, double sx, double sy)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (BoxKeys.Contains(key, StringComparer.OrdinalIgnoreCase) && value is JsonArray box && box.Count == 4 && box.All(v => v?.GetValueKind() == JsonValueKind.Number))
                    {
                        // [x, y, width, height]
                        obj[key] = new JsonArray(JsonValue.Create(Number(box[0]) * sx), JsonValue.Create(Number(box[1]) * sy), JsonValue.Create(Number(box[2]) * sx), JsonValue.Create(Number(box[3]) * sy));
                    }
                    else
                    {
                        Scale(value, sx, sy);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Scale(item, sx, sy);
                }

                break;
        }
    }

    private static bool HasText(JsonObject item)
    {
        var content = item["Content"];
        var text = content switch
        {
            JsonObject c when c["Text"]?.GetValueKind() == JsonValueKind.String => c["Text"]!.GetValue<string>(),
            JsonObject c when c["Value"]?.GetValueKind() == JsonValueKind.String => c["Value"]!.GetValue<string>(),
            JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
            _ => null,
        };
        return !string.IsNullOrWhiteSpace(text);
    }

    private static int PageNumber(JsonObject page, int fallback) =>
        page["PageNumber"]?.GetValueKind() == JsonValueKind.Number ? (int)Number(page["PageNumber"]) : fallback;

    private static double Number(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<double>() : 0d;
}
