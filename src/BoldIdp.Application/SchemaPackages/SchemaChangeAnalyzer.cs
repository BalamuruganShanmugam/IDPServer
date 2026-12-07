using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

public enum SchemaFieldChangeKind
{
    Added = 0,
    Removed = 1,
    Renamed = 2,
    TypeChanged = 3,

    /// <summary>A field's matching settings changed: aliases, confidence threshold, required or display name.</summary>
    SettingsChanged = 4,

    /// <summary>A business rule was added, removed or edited. <c>Path</c> holds the rule id.</summary>
    RuleChanged = 5,
}

/// <summary>
/// One change between two versions of a schema. Paths are dotted ("Payment.dueDate", "LineItems.Amount"). <c>Detail</c> says what
/// changed for <see cref="SchemaFieldChangeKind.SettingsChanged"/> and <see cref="SchemaFieldChangeKind.RuleChanged"/>.
/// </summary>
public sealed record SchemaFieldChange(SchemaFieldChangeKind Kind, string Path, string? NewPath = null, string? OldType = null, string? NewType = null, string? Detail = null)
{
    /// <summary>The wording shown to people: "Renamed: a to b", "Removed: a", "Type changed: a (string to number)", "Added: a".</summary>
    public string Describe() => Kind switch
    {
        SchemaFieldChangeKind.Renamed => $"Renamed: {Path} to {NewPath}",
        SchemaFieldChangeKind.Removed => $"Removed: {Path}",
        SchemaFieldChangeKind.TypeChanged => $"Type changed: {Path} ({OldType} to {NewType})",
        SchemaFieldChangeKind.SettingsChanged => $"Settings changed: {Path} ({Detail})",
        SchemaFieldChangeKind.RuleChanged => $"Rule {Detail}: {Path}",
        _ => $"Added: {Path}",
    };

    /// <summary>A change that can break mappings or stored values made with the old schema: a field removed, renamed or retyped.</summary>
    public bool IsBreaking => Kind is SchemaFieldChangeKind.Removed or SchemaFieldChangeKind.Renamed or SchemaFieldChangeKind.TypeChanged;
}

/// <summary>
/// Lists the changes between two schemas: fields added, removed, renamed or changed in type; field settings changed (aliases,
/// confidence threshold, required, display name); business rules added, removed or edited. Fields are compared by dotted path, so table
/// columns and group members are covered. Display order alone is not a change. Fields carry a permanent id: a field whose id is now on
/// another path was renamed (or moved), a field whose id is gone was removed. Only fields saved before ids existed are guessed: a removed
/// and an added field of the same type under the same parent, one each, are reported as a rename, unless the caller lists the old path
/// in <c>notRenamed</c>. Pure.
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
        // Ids decide only when the new schema carries them (the editor keeps them). A caller that sends no ids at all (API, older
        // client, hand-edited JSON) is compared the way schemas were before ids existed.
        var useIds = now.Values.Any(v => v.Field.Id is not null);
        string? IdOf(FieldDefinition f) => useIds ? f.Id : null;
        var oldIds = old.Values.Select(v => IdOf(v.Field)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var addedById = added.Where(a => IdOf(a.Value.Field) is not null).GroupBy(a => a.Value.Field.Id!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);
        // An added field that has no id, or an id no old field had, is new or (for old fields without ids) possibly a guessed rename.
        bool Unidentified(KeyValuePair<string, Entry> a) => IdOf(a.Value.Field) is not { } id || !oldIds.Contains(id);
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

                // Known identity: its id is on another path (renamed or moved), or it is gone (removed). No guessing.
                if (IdOf(gone.Value.Field) is { } id)
                {
                    if (addedById.TryGetValue(id, out var to) && !pairedAdds.Contains(to))
                    {
                        changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Renamed, gone.Value.Path, now[to].Path));
                        pairedAdds.Add(to);
                        renamedParents.Add((gone.Key, to));
                    }
                    else
                    {
                        changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Removed, gone.Value.Path));
                    }

                    continue;
                }

                var sameParentAdded = added.Where(a => string.Equals(a.Value.Parent, RenamedParent(gone.Value.Parent, renamedParents), StringComparison.OrdinalIgnoreCase) && !pairedAdds.Contains(a.Key) && Unidentified(a)).ToList();
                var candidates = sameParentAdded.Where(a => a.Value.Field.DataType == gone.Value.Field.DataType).ToList();
                var sameTypeRemoved = group.Count(r => IdOf(r.Value.Field) is null && r.Value.Field.DataType == gone.Value.Field.DataType);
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

        // Settings of every field that still exists; a renamed field, or one under a renamed table or group, is compared with its old self.
        var renames = changes.Where(c => c.Kind == SchemaFieldChangeKind.Renamed).ToList();
        foreach (var (key, n) in now)
        {
            var rename = renames.FirstOrDefault(r => string.Equals(key, r.NewPath, StringComparison.OrdinalIgnoreCase) || key.StartsWith(r.NewPath + ".", StringComparison.OrdinalIgnoreCase));
            var oldKey = rename is null ? key : rename.Path + key[rename.NewPath!.Length..];
            if (!old.TryGetValue(oldKey, out var o)) continue;
            var detail = SettingsDifference(o.Field, n.Field, renamed: string.Equals(key, rename?.NewPath, StringComparison.OrdinalIgnoreCase));
            if (detail is not null) changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.SettingsChanged, n.Path, Detail: detail));
        }

        // Added fields under a newly added parent are covered by the parent.
        var addedPaths = added.Where(a => !pairedAdds.Contains(a.Key)).Select(a => a.Key).ToList();
        foreach (var path in addedPaths.Where(p => !addedPaths.Any(q => p.StartsWith(q + ".", StringComparison.OrdinalIgnoreCase))))
            changes.Add(new SchemaFieldChange(SchemaFieldChangeKind.Added, now[path].Path));

        changes.AddRange(RuleChanges(before.Rules, after.Rules));
        return changes;
    }

    /// <summary>What changed in a field's matching settings, in words ("aliases, required"); null when nothing did.</summary>
    private static string? SettingsDifference(FieldDefinition o, FieldDefinition n, bool renamed)
    {
        var parts = new List<string>();
        if (!o.Hints.Select(h => h.Trim()).OrderBy(h => h, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(n.Hints.Select(h => h.Trim()).OrderBy(h => h, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
            parts.Add("aliases");
        if (o.ConfidenceThreshold != n.ConfidenceThreshold)
            parts.Add($"confidence {(o.ConfidenceThreshold?.ToString() ?? "default")} to {(n.ConfidenceThreshold?.ToString() ?? "default")}");
        if (o.Required != n.Required) parts.Add(n.Required ? "now required" : "no longer required");
        // A rename usually brings a new display name with it; that is part of the rename, not a separate change.
        if (!renamed && !string.Equals(o.DisplayName, n.DisplayName, StringComparison.Ordinal)) parts.Add("display name");
        if (!renamed && !string.Equals(o.Name, n.Name, StringComparison.Ordinal)) parts.Add("name letter case");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>Business rules added, removed or edited, compared by id.</summary>
    private static IEnumerable<SchemaFieldChange> RuleChanges(IReadOnlyList<SchemaRuleDefinition> before, IReadOnlyList<SchemaRuleDefinition> after)
    {
        var old = before.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var now = after.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var (id, rule) in now)
        {
            if (!old.TryGetValue(id, out var was)) yield return new SchemaFieldChange(SchemaFieldChangeKind.RuleChanged, rule.Id, Detail: "added");
            else if (!was.Equals(rule)) yield return new SchemaFieldChange(SchemaFieldChangeKind.RuleChanged, rule.Id, Detail: "edited");
        }

        foreach (var (id, rule) in old)
            if (!now.ContainsKey(id)) yield return new SchemaFieldChange(SchemaFieldChangeKind.RuleChanged, rule.Id, Detail: "removed");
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
