using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// One node of the schema as the review data form shows it (ABBYY Vantage Manual Review): a simple field, a multiple-items field,
/// a table (its children are columns) or a group (its children are fields, tables or groups). <c>Path</c> is dotted, such as
/// <c>LineItems.Amount</c>.
/// </summary>
public sealed record ReviewSchemaNodeDto(
    string Path,
    string Name,
    string DisplayName,
    string Kind,
    bool Required,
    bool MultipleItems,
    IReadOnlyList<ReviewSchemaNodeDto> Children);

/// <summary>
/// Where an extracted field sits in the schema: its leaf path; inside a table, a repeating group or a multiple-items field, its 1-based
/// row (for a repeating group's own members, the group item); and, for a table or multiple-items field inside a repeating group, the
/// 1-based item of that group the row belongs to (ABBYY nesting). ItemIndex is null when the extracted name carries no item number.
/// </summary>
public sealed record ReviewFieldPlacement(string? SchemaPath, int? RowIndex, bool Required, int? ItemIndex = null);

/// <summary>
/// Places the flat extracted fields of a review on the package schema (S005R FR-7D.1), so the review screen can show tables as
/// grids, groups as sections and multiple-items fields as lists. Extracted names are matched to schema names ignoring case and
/// punctuation. A numbered name ("Amount", "Amount (2)") is that row; the same name stored several times without a number is a row per
/// occurrence, in extraction order; a dotted name ("LineItems.Amount (2)") is matched by path.
/// A bare name is placed on the top-level field of that name, otherwise on the one column or group member of that name; a name
/// that matches several columns, or none, is left unplaced and shown with the other fields. Pure and deterministic.
/// </summary>
public static class ReviewFieldStructure
{
    public const string FieldKind = "field";
    public const string MultipleKind = "multiple";
    public const string TableKind = "table";
    public const string GroupKind = "group";

    private static readonly Regex Occurrence = new(@"^(?<base>.*?)\s*\((?<n>\d+)\)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex IndexedSegment = new(@"^(?<name>[^\[\]]+)\[(?<n>\d+)\]$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // RowSegment: the path segment whose repetition is the row (-1: not repeating). ItemSegment: the enclosing repeating group's
    // segment when the row comes from a table or multiple-items field inside it (-1: none). Segments count from 0.
    private sealed record Leaf(string Path, string Name, bool Required, int RowSegment, int ItemSegment, bool TopLevel)
    {
        public bool Repeats => RowSegment >= 0;
    }

    public static IReadOnlyList<ReviewSchemaNodeDto> Nodes(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return schema.Fields.Select(f => Node(f, null)).ToList();
    }

    private static ReviewSchemaNodeDto Node(FieldDefinition field, string? parent)
    {
        var path = parent is null ? field.Name : $"{parent}.{field.Name}";
        var kind = field.DataType switch
        {
            FieldDataType.Table => TableKind,
            FieldDataType.Object => GroupKind,
            FieldDataType.Array => MultipleKind,
            _ => field.MultipleItems ? MultipleKind : FieldKind,
        };
        return new ReviewSchemaNodeDto(path, field.Name, field.DisplayName, kind, field.Required, field.MultipleItems,
            field.Children.Select(c => Node(c, path)).ToList());
    }

    public static IReadOnlyList<ReviewFieldPlacement> Place(IReadOnlyList<string> fieldNames, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(fieldNames);
        ArgumentNullException.ThrowIfNull(schema);
        var leaves = new List<Leaf>();
        Collect(schema.Fields, null, 0, [], leaves);
        var byPath = leaves.GroupBy(l => Normalize(l.Path)).ToDictionary(g => g.Key, g => g.First());
        var byName = leaves.GroupBy(l => Normalize(l.Name)).ToDictionary(g => g.Key, g => g.ToList());

        // Fields stored with the same name and no "(n)" suffix are rows in the order they were extracted.
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        return fieldNames.Select(raw =>
        {
            // ABBYY-style indexed path from an extractor that keeps nesting: "Accounts[2].Transactions[3].Date".
            if (TryIndexed(raw ?? string.Empty, out var indexedPath, out var indexes))
            {
                if (!byPath.TryGetValue(Normalize(indexedPath), out var exact)) return new ReviewFieldPlacement(null, null, false);
                int? At(int segment) => segment >= 0 && indexes.TryGetValue(segment, out var n) ? n : null;
                return new ReviewFieldPlacement(exact.Path, exact.Repeats ? At(exact.RowSegment) ?? 1 : null, exact.Required, At(exact.ItemSegment));
            }

            var (name, occurrence, numbered) = Split(raw ?? string.Empty);
            var key = Normalize(name);
            seen[key] = seen.TryGetValue(key, out var count) ? count + 1 : 1;
            if (!numbered) occurrence = seen[key];
            Leaf? leaf = null;
            if (name.Contains('.')) byPath.TryGetValue(Normalize(name), out leaf);
            else if (byName.TryGetValue(Normalize(name), out var named))
                leaf = named.FirstOrDefault(l => l.TopLevel) ?? (named.Count == 1 ? named[0] : null);
            return leaf is null
                ? new ReviewFieldPlacement(null, null, false)
                : new ReviewFieldPlacement(leaf.Path, leaf.Repeats ? occurrence : null, leaf.Required);
        }).ToList();
    }

    /// <summary>
    /// Required schema fields that must have an extracted field (FR-7D.4): required simple fields outside tables and repeating
    /// groups. Tables are not listed: rows cannot be added in review, so a required table is enforced through its required columns
    /// on the rows that exist. <c>Name</c> is the schema name used for a Missing field.
    /// </summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<string> Paths)> RequiredWithoutRows(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var result = new List<(string, IReadOnlyList<string>)>();
        void Walk(IReadOnlyList<FieldDefinition> fields, string? parent, bool inRepeating)
        {
            foreach (var field in fields)
            {
                var path = parent is null ? field.Name : $"{parent}.{field.Name}";
                if (field.DataType == FieldDataType.Table)
                {
                    continue;
                }

                if (field.DataType == FieldDataType.Object)
                {
                    Walk(field.Children, path, inRepeating || field.MultipleItems);
                }
                else if (field.Required && !inRepeating)
                {
                    result.Add((field.Name, [path]));
                }
            }
        }

        Walk(schema.Fields, null, false);
        return result;
    }

    // repeating: segments of the enclosing repeating groups, outermost first.
    private static void Collect(IReadOnlyList<FieldDefinition> fields, string? parent, int depth, IReadOnlyList<int> repeating, List<Leaf> leaves)
    {
        var item = repeating.Count > 0 ? repeating[^1] : -1;
        foreach (var field in fields)
        {
            var path = parent is null ? field.Name : $"{parent}.{field.Name}";
            switch (field.DataType)
            {
                case FieldDataType.Table:
                    foreach (var column in field.Children)
                        leaves.Add(new Leaf($"{path}.{column.Name}", column.Name, column.Required, depth, item, false));
                    break;
                case FieldDataType.Object:
                    Collect(field.Children, path, depth + 1, field.MultipleItems ? [.. repeating, depth] : repeating, leaves);
                    break;
                default:
                    if (field.MultipleItems || field.DataType == FieldDataType.Array)
                        leaves.Add(new Leaf(path, field.Name, field.Required, depth, item, parent is null));
                    else if (repeating.Count > 0)
                        leaves.Add(new Leaf(path, field.Name, field.Required, item, repeating.Count > 1 ? repeating[^2] : -1, false));
                    else
                        leaves.Add(new Leaf(path, field.Name, field.Required, -1, -1, parent is null));
                    break;
            }
        }
    }

    private static bool TryIndexed(string raw, out string path, out Dictionary<int, int> indexes)
    {
        indexes = new Dictionary<int, int>();
        path = string.Empty;
        if (!raw.Contains('[')) return false;
        var names = new List<string>();
        var segments = raw.Trim().Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var m = IndexedSegment.Match(segments[i].Trim());
            if (m.Success && int.TryParse(m.Groups["n"].Value, out var n) && n > 0)
            {
                names.Add(m.Groups["name"].Value);
                indexes[i] = n;
            }
            else if (segments[i].Contains('[') || segments[i].Contains(']'))
            {
                return false;
            }
            else
            {
                names.Add(segments[i].Trim());
            }
        }

        path = string.Join('.', names);
        return true;
    }

    private static (string Name, int Occurrence, bool Numbered) Split(string raw)
    {
        var m = Occurrence.Match(raw.Trim());
        return m.Success && int.TryParse(m.Groups["n"].Value, out var n) && n > 0 ? (m.Groups["base"].Value, n, true) : (raw.Trim(), 1, false);
    }

    // Dots are kept so "LineItems.Amount" and "LineItemsAmount" stay different paths.
    private static string Normalize(string name) => Regex.Replace(name, "[^A-Za-z0-9.]", string.Empty).ToLowerInvariant();
}
