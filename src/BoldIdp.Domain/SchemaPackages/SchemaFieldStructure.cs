using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>
/// Structure rules for tables, groups and repeating fields (FR-7D.1), following the ABBYY Vantage field model:
/// <list type="bullet">
/// <item>A Table has at least one column. Columns are simple fields: no tables, groups or nested columns, and no
/// "Allow multiple items", because each cell holds one value and the rows already repeat. A table itself cannot allow multiple items.</item>
/// <item>A Group (<see cref="FieldDataType.Object"/>) has at least one member, and its members can be fields, tables or groups.
/// A group can allow multiple items (a repeating group). A repeating group nested inside another group cannot hold tables,
/// repeating groups or multiple-items fields.</item>
/// <item>Every other type is a simple field and has no children.</item>
/// </list>
/// Names are unique among siblings (case-insensitive) and are referenced by dotted path, such as <c>LineItems.Quantity</c>.
/// Pure: returns error messages and never throws for invalid content.
/// </summary>
public static class SchemaFieldStructure
{
    /// <summary>Levels of nesting allowed, counting the top level and table columns (ABBYY Vantage: at most 3).</summary>
    public const int MaxDepth = 3;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static bool IsContainer(FieldDataType type) => type is FieldDataType.Table or FieldDataType.Object;

    public static IReadOnlyList<string> Check(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var errors = new List<string>();
        foreach (var field in schema.Fields)
            CheckField(field, field.Name, depth: 1, parentIsTable: false, errors);
        return errors;
    }

    private static void CheckField(FieldDefinition field, string path, int depth, bool parentIsTable, List<string> errors)
    {
        if (depth > MaxDepth)
        {
            errors.Add($"Field '{path}' is nested too deeply; at most {MaxDepth} levels are allowed.");
            return;
        }

        if (parentIsTable)
        {
            if (IsContainer(field.DataType) || field.DataType == FieldDataType.Array)
                errors.Add($"Column '{path}' must be a simple field; tables and groups cannot be table columns.");
            if (field.MultipleItems)
                errors.Add($"Column '{path}' cannot allow multiple items; each cell holds one value.");
        }

        switch (field.DataType)
        {
            case FieldDataType.Table:
                if (field.Children.Count == 0) errors.Add($"Table '{path}' needs at least one column.");
                if (field.MultipleItems) errors.Add($"Table '{path}' cannot allow multiple items; its rows already repeat.");
                break;
            case FieldDataType.Object:
                if (field.Children.Count == 0) errors.Add($"Group '{path}' needs at least one field.");
                if (field.MultipleItems && depth >= 2)
                    foreach (var child in field.Children.Where(c => c.DataType == FieldDataType.Table || c.MultipleItems || c.DataType == FieldDataType.Array))
                        errors.Add($"'{path}.{child.Name}': a repeating group inside another group cannot hold tables, repeating groups or multiple-items fields.");
                break;
            default:
                if (field.Children.Count > 0) errors.Add($"Field '{path}' is a {field.DataType.ToString().ToLowerInvariant()} field and cannot have columns or child fields.");
                return;
        }

        CheckSiblings(field.Children, path, errors);
        foreach (var child in field.Children)
            CheckField(child, $"{path}.{child.Name}", depth + 1, field.DataType == FieldDataType.Table, errors);
    }

    private static void CheckSiblings(IReadOnlyList<FieldDefinition> children, string parentPath, List<string> errors)
    {
        foreach (var child in children.Where(c => c.Name.Contains('.')))
            errors.Add($"Field name '{parentPath}.{child.Name}' cannot contain '.'.");

        foreach (var g in children.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate field name: {parentPath}.{g.Key}");

        foreach (var g in children.GroupBy(c => c.DisplayOrder).Where(g => g.Count() > 1))
            errors.Add($"Duplicate display order {g.Key} in '{parentPath}'.");

        foreach (var child in children.Where(c => c.Pattern is not null))
        {
            try { _ = new Regex(child.Pattern!, RegexOptions.None, RegexTimeout); }
            catch (ArgumentException) { errors.Add($"Invalid pattern for field: {parentPath}.{child.Name}"); }
        }
    }

    /// <summary>Every field with its dotted path, depth-first in display order of the lists as stored.</summary>
    public static IEnumerable<(string Path, FieldDefinition Field)> Flatten(IEnumerable<FieldDefinition> fields, string? parentPath = null)
    {
        foreach (var field in fields)
        {
            var path = parentPath is null ? field.Name : $"{parentPath}.{field.Name}";
            yield return (path, field);
            foreach (var nested in Flatten(field.Children, path))
                yield return nested;
        }
    }
}
