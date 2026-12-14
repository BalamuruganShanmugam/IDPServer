using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Domain;

namespace BoldIdp.Infrastructure;

/// <summary>
/// On some scans the data extractor returns the whole page as one table: purchase_order_03.png came back as a single table covering 96% of
/// the page, with overlapping cells, the item rows merged with their neighbours and "PO TOTAL" cut to "PO T". No table rule can read that
/// back reliably. Such a page is replaced by its OCR lines, each as a text object with its own box, so the usual readers apply ("Label:
/// value" lines, several pairs on one line, label boxes beside value boxes, item tables written as lines, "label amount" lines) and every
/// field gets the box of its line. Pages without such a table are never touched. Pure.
/// </summary>
public static class OcrGridPages
{
    /// <summary>Share of the page a table must cover to count as the whole page read as one table.</summary>
    public const double PageSizedShare = 0.85;

    /// <summary>Confidence given to a line read by OCR: below auto-approval, so a person checks the fields.</summary>
    public const double LineConfidence = 0.7;

    /// <summary>Numbers of the pages holding a table that covers at least <see cref="PageSizedShare"/> of the page.</summary>
    public static IReadOnlyList<int> PageSizedTablePages(string rawJson)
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
            var width = Number(page["Width"]);
            var height = Number(page["Height"]);
            if (width <= 0 || height <= 0 || page["PageObjects"] is not JsonArray objects)
            {
                continue;
            }

            var pageSized = objects.OfType<JsonObject>().Any(o =>
                o["Type"]?.GetValueKind() == JsonValueKind.String
                && string.Equals(o["Type"]!.GetValue<string>(), "Table", StringComparison.OrdinalIgnoreCase)
                && o["Bounds"] is JsonArray { Count: 4 } b
                && Number(b[2]) * Number(b[3]) >= PageSizedShare * width * height);
            if (pageSized)
            {
                result.Add(page["PageNumber"]?.GetValueKind() == JsonValueKind.Number ? (int)Number(page["PageNumber"]) : index);
            }
        }

        return result;
    }

    /// <summary>
    /// The extractor output with the objects of each listed page replaced by that page's OCR lines, converted from image pixels to the page's
    /// units. A page without OCR lines or sizes is left as it is. <paramref name="replaced"/> counts the pages replaced.
    /// </summary>
    public static string Replace(string rawJson, IReadOnlyCollection<int> pageNumbers, IReadOnlyList<OcrTextLine> lines, out int replaced)
    {
        replaced = 0;
        if (pageNumbers.Count == 0 || lines.Count == 0 || JsonNode.Parse(rawJson) is not JsonObject root || root["Pages"] is not JsonArray pages)
        {
            return rawJson;
        }

        var index = 0;
        foreach (var page in pages.OfType<JsonObject>())
        {
            index++;
            var number = page["PageNumber"]?.GetValueKind() == JsonValueKind.Number ? (int)Number(page["PageNumber"]) : index;
            var width = Number(page["Width"]);
            var height = Number(page["Height"]);
            if (!pageNumbers.Contains(number) || width <= 0 || height <= 0)
            {
                continue;
            }

            var objects = new JsonArray();
            foreach (var line in lines.Where(l => l.PageNumber == number && !string.IsNullOrWhiteSpace(l.Text)).OrderBy(l => l.Y).ThenBy(l => l.X))
            {
                if (line.ImageWidth is not > 0m || line.ImageHeight is not > 0m)
                {
                    continue;
                }

                var sx = width / (double)line.ImageWidth.Value;
                var sy = height / (double)line.ImageHeight.Value;
                objects.Add(new JsonObject
                {
                    ["Type"] = "Text",
                    ["Bounds"] = new JsonArray(
                        JsonValue.Create((double)line.X * sx), JsonValue.Create((double)line.Y * sy),
                        JsonValue.Create((double)line.Width * sx), JsonValue.Create((double)line.Height * sy)),
                    ["Content"] = new JsonObject { ["Text"] = line.Text.Trim() },
                    ["Confidence"] = LineConfidence,
                });
            }

            if (objects.Count == 0)
            {
                continue;
            }

            page["PageObjects"] = objects;
            replaced++;
        }

        return replaced == 0 ? rawJson : root.ToJsonString();
    }

    private static double Number(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<double>() : 0d;
}
