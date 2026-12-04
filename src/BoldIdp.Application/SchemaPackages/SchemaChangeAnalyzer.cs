using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// Lists the schema edits that can break documents already processed: a field removed, renamed or changed in type. Fields are compared by
/// dotted path, so table columns and group members are covered. Adding a field or editing keywords, display name, order or Required
/// is not risky. A removed and an added field of the same type under the same parent, one each, are reported as a rename. Pure.
/// </summary>
public static class SchemaChangeAnalyzer
{
    public static IReadOnlyList<string> FindBreakingChanges(SchemaDefinition before, SchemaDefinition after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var old = Flatten(before.Fields);
        var now = Flatten(after.Fields);
        var changes = new List<string>();

        var removed = old.Where(o => !now.ContainsKey(o.Key)).ToList();
        var added = now.Where(n => !old.ContainsKey(n.Key)).ToList();
        foreach (var group in removed.GroupBy(r => r.Value.Parent, StringComparer.OrdinalIgnoreCase))
        {
            var sameParentAdded = added.Where(a => string.Equals(a.Value.Parent, group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var gone in group)
            {
                var candidates = sameParentAdded.Where(a => a.Value.Field.DataType == gone.Value.Field.DataType).ToList();
                var sameTypeRemoved = group.Count(r => r.Value.Field.DataType == gone.Value.Field.DataType);
                if (candidates.Count == 1 && sameTypeRemoved == 1)
                    changes.Add($"Renamed: {gone.Value.Path} to {candidates[0].Value.Path}");
                else
                    changes.Add($"Removed: {gone.Value.Path}");
            }
        }

        foreach (var (key, o) in old)
            if (now.TryGetValue(key, out var n) && o.Field.DataType != n.Field.DataType)
                changes.Add($"Type changed: {o.Path} ({o.Field.DataType} to {n.Field.DataType})");

        return changes;
    }

    private sealed record Entry(string Path, string Parent, FieldDefinition Field);

    private static Dictionary<string, Entry> Flatten(IReadOnlyList<FieldDefinition> fields, string parent = "")
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            var path = parent.Length == 0 ? field.Name : $"{parent}.{field.Name}";
            result[path] = new Entry(path, parent, field);
            foreach (var child in Flatten(field.Children, path)) result[child.Key] = child.Value;
        }

        return result;
    }
}
