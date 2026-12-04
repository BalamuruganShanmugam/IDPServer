using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

public enum SchemaFieldChangeKind
{
    Added = 0,
    Removed = 1,
    Renamed = 2,
    TypeChanged = 3,
}

/// <summary>One field-level change between two versions of a schema. Paths are dotted ("Payment.dueDate", "LineItems.Amount").</summary>
public sealed record SchemaFieldChange(SchemaFieldChangeKind Kind, string Path, string? NewPath = null, string? OldType = null, string? NewType = null)
{
    /// <summary>The wording shown to people: "Renamed: a to b", "Removed: a", "Type changed: a (string to number)", "Added: a".</summary>
    public string Describe() => Kind switch
    {
        SchemaFieldChangeKind.Renamed => $"Renamed: {Path} to {NewPath}",
        SchemaFieldChangeKind.Removed => $"Removed: {Path}",
        SchemaFieldChangeKind.TypeChanged => $"Type changed: {Path} ({OldType} to {NewType})",
        _ => $"Added: {Path}",
    };

    /// <summary>A change that can affect documents and mappings made with the old schema (everything but an added field).</summary>
    public bool IsBreaking => Kind != SchemaFieldChangeKind.Added;
}

/// <summary>
/// Lists the field changes between two schemas: added, removed, renamed or changed in type. Fields are compared by dotted path, so table
/// columns and group members are covered. Editing keywords, display name, order or Required is not a field change. A removed and an
/// added field of the same type under the same parent, one each, are reported as a rename, unless the caller lists the old path in
/// <c>notRenamed</c> (the person said it is really a removal plus a new field). Pure.
/// </summary>
public static class SchemaChangeAnalyzer
{
    public static IReadOnlyList<string> FindBreakingChanges(SchemaDefinition before, SchemaDefinition after) =>
        FindChanges(before, after).Where(c => c.IsBreaking).Select(c => c.Describe()).ToList();

    public static IReadOnlyList<SchemaFieldChange> FindChanges(SchemaDefinition before, SchemaDefinition after, IEnumerable<string>? notRenamed = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var separate = new HashSet<string>(notRenamed ?? [], StringComparer.OrdinalIgnoreCase);
        var old = Flatten(before.Fields);
        var now = Flatten(after.Fields);
        var changes = new List<SchemaFieldChange>();

        var removed = old.Where(o => !now.ContainsKey(o.Key)).ToList();
        var added = now.Where(n => !old.ContainsKey(n.Key)).ToList();
        var pairedAdds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A field under a renamed parent is carried by the parent's rename, so only the topmost renamed path is reported.
        var renamedParents = new List<(string From, string To)>();
        foreach (var group in removed.OrderBy(r => r.Key.Count(ch => ch == '.')).GroupBy(r => r.Value.Parent, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var gone in group)
            {
                var parent = renamedParents.FirstOrDefault(p => gone.Key.StartsWith(p.From + ".", StringComparison.OrdinalIgnoreCase));
                if (parent.From is not null)
                {
                    var moved = parent.To + gone.Key[parent.From.Length..];
                    if (now.ContainsKey(moved)) { pairedAdds.Add(moved); continue; }
                }

                var sameParentAdded = added.Where(a => string.Equals(a.Value.Parent, RenamedParent(gone.Value.Parent, renamedParents), StringComparison.OrdinalIgnoreCase) && !pairedAdds.Contains(a.Key)).ToList();
                var candidates = sameParentAdded.Where(a => a.Value.Field.DataType == gone.Value.Field.DataType).ToList();
                var sameTypeRemoved = group.Count(r => r.Value.Field.DataType == gone.Value.Field.DataType);
                if (!separate.Contains(gone.Key) && candidates.Count == 1 && sameTypeRemoved == 1)
                {
                    changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Renamed, gone.Value.Path, candidates[0].Value.Path));
                    pairedAdds.Add(candidates[0].Key);
                    renamedParents.Add((gone.Key, candidates[0].Key));
                }
                else
                {
                    changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Removed, gone.Value.Path));
                }
            }
        }

        foreach (var (key, o) in old)
            if (now.TryGetValue(key, out var n) && o.Field.DataType != n.Field.DataType)
                changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.TypeChanged, o.Path, null, TypeName(o.Field.DataType), TypeName(n.Field.DataType)));

        // Added fields under a newly added parent are covered by the parent.
        var addedPaths = added.Where(a => !pairedAdds.Contains(a.Key)).Select(a => a.Key).ToList();
        foreach (var path in addedPaths.Where(p => !addedPaths.Any(q => p.StartsWith(q + ".", StringComparison.OrdinalIgnoreCase))))
            changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Added, now[path].Path));

        return changes;
    }

    private static string RenamedParent(string parent, List<(string From, string To)> renamed)
    {
        foreach (var (from, to) in renamed)
        {
            if (string.Equals(parent, from, StringComparison.OrdinalIgnoreCase)) return to;
            if (parent.StartsWith(from + ".", StringComparison.OrdinalIgnoreCase)) return to + parent[from.Length..];
        }

        return parent;
    }

    private static string TypeName(FieldDataType type) => type.ToString();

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
