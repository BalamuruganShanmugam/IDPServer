using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Exports;

/// <summary>
/// The export payload, shaped like the schema (S005R FR-7D.5), as ABBYY Vantage exports it: a simple field is a value, a
/// table an array of row objects (column name to value) and a group an object. Only schema fields are exported; an extracted value that matches no schema field is left out. Every schema
/// field is present: a simple field without a value is null and a table without rows is an empty array, so receivers see one shape.
/// Rows are placed by <see cref="ReviewFieldStructure"/>.
/// </summary>
public static class StructuredPayload
{
    private sealed record Entry(string? Value, int Row);

    public static JsonObject Build(SchemaDefinition schema, IReadOnlyList<DocumentExtractionField> fields)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(fields);
        var placements = ReviewFieldStructure.Place(fields.Select(f => f.FieldName).ToList(), schema);
        var byPath = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < fields.Count; i++)
        {
            var p = placements[i];
            if (p.SchemaPath is null) continue;
            var value = string.IsNullOrEmpty(fields[i].FieldValue) ? null : fields[i].FieldValue;
            if (!byPath.TryGetValue(p.SchemaPath, out var list)) byPath[p.SchemaPath] = list = [];
            list.Add(new Entry(value, p.RowIndex ?? 1));
        }

        var root = new JsonObject();
        foreach (var field in schema.Fields) root[field.Name] = Node(field, field.Name, byPath);
        return root;
    }

    private static JsonNode? Node(FieldDefinition field, string path, Dictionary<string, List<Entry>> byPath)
    {
        IEnumerable<Entry> At(string p) => byPath.TryGetValue(p, out var l) ? l : [];
        switch (field.DataType)
        {
            case FieldDataType.Table:
                {
                    var cells = field.Children.SelectMany(c => At($"{path}.{c.Name}").Select(e => (Column: c.Name, e)));
                    var rows = new JsonArray();
                    foreach (var row in cells.GroupBy(x => x.e.Row).OrderBy(g => g.Key))
                    {
                        var obj = new JsonObject();
                        foreach (var column in field.Children)
                            obj[column.Name] = row.FirstOrDefault(x => x.Column == column.Name).e?.Value is { } v ? JsonValue.Create(v) : null;
                        rows.Add(obj);
                    }

                    return rows;
                }
            case FieldDataType.Object:
                {
                    var obj = new JsonObject();
                    foreach (var child in field.Children) obj[child.Name] = Node(child, $"{path}.{child.Name}", byPath);
                    return obj;
                }
            default:
                {
                    var entry = At(path).OrderBy(e => e.Row).FirstOrDefault();
                    return entry?.Value is { } value ? JsonValue.Create(value) : null;
                }
        }
    }

    /// <summary>Plain .NET values for the dispatchers: objects become dictionaries, arrays lists, scalars strings.</summary>
    public static Dictionary<string, object?> ToTree(JsonElement root) =>
        root.EnumerateObject().ToDictionary(p => p.Name, p => ToValue(p.Value));

    private static object? ToValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => ToTree(e),
        JsonValueKind.Array => e.EnumerateArray().Select(ToValue).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => e.ToString(),
    };

    /// <summary>
    /// XML with the same nesting: an object is an element per property; an array repeats its element, named "Row" for objects and
    /// "Value" for plain values, inside the property's element.
    /// </summary>
    public static XElement ToXml(IReadOnlyDictionary<string, object?> payload, string rootName = "Document")
    {
        ArgumentNullException.ThrowIfNull(payload);
        var root = new XElement(XmlConvert.EncodeLocalName(rootName));
        foreach (var (key, value) in payload) root.Add(Element(key, value));
        return root;
    }

    private static XElement Element(string name, object? value)
    {
        var element = new XElement(XmlConvert.EncodeLocalName(name));
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> obj:
                foreach (var (k, v) in obj) element.Add(Element(k, v));
                break;
            case IEnumerable<object?> list when value is not string:
                foreach (var v in list) element.Add(Element(v is IReadOnlyDictionary<string, object?> ? "Row" : "Value", v));
                break;
            default:
                element.Value = value?.ToString() ?? string.Empty;
                break;
        }

        return element;
    }

    /// <summary>
    /// CSV, one row: nested values are flattened to indexed paths in payload order, such as "LineItems[2].Amount" and
    /// "Accounts[1].Transactions[3].Date", so one document stays one record.
    /// </summary>
    public static string ToCsv(IReadOnlyDictionary<string, object?> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var cells = new List<(string Path, string Value)>();
        foreach (var (key, value) in payload) Flatten(key, value, cells);
        return string.Join(",", cells.Select(c => Csv(c.Path))) + "\n" + string.Join(",", cells.Select(c => Csv(c.Value))) + "\n";
    }

    private static void Flatten(string path, object? value, List<(string, string)> into)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> obj:
                foreach (var (k, v) in obj) Flatten($"{path}.{k}", v, into);
                break;
            case IEnumerable<object?> list when value is not string:
                var i = 0;
                foreach (var v in list) Flatten($"{path}[{++i}]", v, into);
                break;
            default:
                into.Add((path, value?.ToString() ?? string.Empty));
                break;
        }
    }

    // Quotes every cell and prefixes formula characters so spreadsheet apps do not run values as formulas.
    private static string Csv(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static string Serialize(JsonObject payload) => payload.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    public static string Hash(string snapshot) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
}
