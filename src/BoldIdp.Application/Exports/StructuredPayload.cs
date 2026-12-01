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
/// multiple-items field an array of values, a table an array of row objects (column name to value), a group an object, and a
/// repeating group an array of item objects. A table or multiple-items field inside a repeating group is nested in each item, holding
/// only that item's rows. Only schema fields are exported; an extracted value that matches no schema field is left out. Every schema
/// field is present: a simple field without a value is null and a table without rows is an empty array, so receivers see one shape.
/// Rows and items are placed by <see cref="ReviewFieldStructure"/>; a nested row whose name carries no item number goes to item 1.
/// </summary>
public static class StructuredPayload
{
    private sealed record Entry(string? Value, int Row, int Item);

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
            list.Add(new Entry(value, p.RowIndex ?? 1, p.ItemIndex ?? 1));
        }

        var root = new JsonObject();
        foreach (var field in schema.Fields) root[field.Name] = Node(field, field.Name, null, byPath);
        return root;
    }

    // item: the repeating-group item being built (null outside a repeating group).
    private static JsonNode? Node(FieldDefinition field, string path, int? item, Dictionary<string, List<Entry>> byPath)
    {
        IEnumerable<Entry> At(string p) => byPath.TryGetValue(p, out var l) ? l : [];
        switch (field.DataType)
        {
            case FieldDataType.Table:
            {
                // Rows of a table inside a repeating group belong to an item; a top-level table has every row.
                var cells = field.Children.SelectMany(c => At($"{path}.{c.Name}").Where(e => item is null || e.Item == item).Select(e => (Column: c.Name, e)));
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
            case FieldDataType.Object when field.MultipleItems && item is null:
            {
                var items = ItemsOf(field, path, byPath).Select(i =>
                {
                    var obj = new JsonObject();
                    foreach (var child in field.Children) obj[child.Name] = Node(child, $"{path}.{child.Name}", i, byPath);
                    return (JsonNode?)obj;
                });
                return new JsonArray(items.ToArray());
            }
            case FieldDataType.Object:
            {
                var obj = new JsonObject();
                foreach (var child in field.Children) obj[child.Name] = Node(child, $"{path}.{child.Name}", item, byPath);
                return obj;
            }
            default:
                if (field.MultipleItems || field.DataType == FieldDataType.Array)
                {
                    var values = At(path).Where(e => item is null || e.Item == item).OrderBy(e => e.Row)
                        .Select(e => e.Value is null ? null : (JsonNode)JsonValue.Create(e.Value)!);
                    return new JsonArray(values.ToArray());
                }

                // Inside a repeating group the member's row is the group item.
                var entry = At(path).Where(e => item is null || e.Row == item).OrderBy(e => e.Row).FirstOrDefault();
                return entry?.Value is { } value ? JsonValue.Create(value) : null;
        }
    }

    // Item numbers of a repeating group: its members' rows and its nested tables' and lists' items, in order.
    private static IEnumerable<int> ItemsOf(FieldDefinition group, string path, Dictionary<string, List<Entry>> byPath)
    {
        var found = new SortedSet<int>();
        void Walk(IReadOnlyList<FieldDefinition> children, string parent)
        {
            foreach (var child in children)
            {
                var childPath = $"{parent}.{child.Name}";
                if (child.DataType == FieldDataType.Table)
                {
                    foreach (var column in child.Children)
                        if (byPath.TryGetValue($"{childPath}.{column.Name}", out var l)) found.UnionWith(l.Select(e => e.Item));
                }
                else if (child.DataType == FieldDataType.Object)
                {
                    Walk(child.Children, childPath);
                }
                else if (byPath.TryGetValue(childPath, out var l))
                {
                    found.UnionWith(child.MultipleItems || child.DataType == FieldDataType.Array ? l.Select(e => e.Item) : l.Select(e => e.Row));
                }
            }
        }

        Walk(group.Children, path);
        return found;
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
