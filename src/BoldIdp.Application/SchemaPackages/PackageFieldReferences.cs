using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// Keeps the parts of a package that name schema fields in step with a schema change, so saving the schema is never blocked by them:
/// the export mapping, validation rules, tests and classification fields. A renamed field (or a field under a renamed group or table)
/// is renamed there; a removed field's mapping entries, validation rules, expected test fields and classification fields are dropped.
/// The schema's own business rules are edited with the schema and are left to the person.
/// </summary>
public static class PackageFieldReferences
{
    /// <summary>The new name of a field reference after the changes, or null when the field was removed. Paths are dotted.</summary>
    public static string? Map(string reference, IReadOnlyList<SchemaFieldChange> changes)
    {
        foreach (var change in changes)
        {
            var hit = string.Equals(reference, change.Path, StringComparison.OrdinalIgnoreCase);
            var under = reference.StartsWith(change.Path + ".", StringComparison.OrdinalIgnoreCase);
            if (!hit && !under) continue;
            switch (change.Kind)
            {
                case SchemaFieldChangeKind.Removed:
                    return null;
                case SchemaFieldChangeKind.Renamed:
                    return change.NewPath + reference[change.Path.Length..];
            }
        }

        return reference;
    }

    public static SchemaPackage Reconcile(SchemaPackage package, IReadOnlyList<SchemaFieldChange> changes)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!changes.Any(c => c.Kind is SchemaFieldChangeKind.Removed or SchemaFieldChangeKind.Renamed)) return package;

        var mappings = package.Mappings.Select(m => Rewrite(m, node => EditArray(node, "entries", entry => EditString(entry, "schemaField", changes)))).ToList();
        var rules = package.ValidationRules.Select(r => Rewrite(r, node => EditString(node, "fieldName", changes))).Where(r => r is not null).Select(r => r!).ToList();
        var tests = package.Tests.Select(t => Rewrite(t, node => EditStringArray(node, "expectedFields", changes))).Select(t => t!).ToList();
        var classifier = Rewrite(package.Classifier, node => EditArray(node, "classificationFields", field => EditString(field, "fieldName", changes)))!;

        return new SchemaPackage(package.Metadata, package.DocumentType, package.SchemaName, package.Schema, classifier, package.Documentation,
            mappings.Select(m => m!).ToList(), tests, rules, package.TestAssetFiles, package.ReviewSettings);
    }

    // Each part is edited as JSON and read back through its own constructor, so its checks still apply. Returns null to drop the part;
    // the same instance when nothing changed.
    private static T? Rewrite<T>(T value, Func<JsonObject, Edit> edit) where T : class
    {
        var node = JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web) as JsonObject;
        if (node is null) return value;
        switch (edit(node))
        {
            case Edit.Drop:
                return null;
            case Edit.Changed:
                try { return node.Deserialize<T>(JsonSerializerOptions.Web) ?? value; }
                // A part that no longer reads back is kept as it was; the package checks then name the problem as before.
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return value; }
            default:
                return value;
        }
    }

    private enum Edit { None, Changed, Drop }

    private static JsonNode? Property(JsonObject node, string name, out string? actual)
    {
        foreach (var (key, value) in node)
        {
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) continue;
            actual = key;
            return value;
        }

        actual = null;
        return null;
    }

    private static Edit EditString(JsonObject node, string name, IReadOnlyList<SchemaFieldChange> changes)
    {
        if (Property(node, name, out var key) is not JsonValue value || !value.TryGetValue<string>(out var text)) return Edit.None;
        var mapped = Map(text, changes);
        if (mapped is null) return Edit.Drop;
        if (mapped == text) return Edit.None;
        node[key!] = mapped;
        return Edit.Changed;
    }

    private static Edit EditStringArray(JsonObject node, string name, IReadOnlyList<SchemaFieldChange> changes)
    {
        if (Property(node, name, out var key) is not JsonArray array) return Edit.None;
        var before = array.Select(i => i?.GetValue<string>()).Where(s => s is not null).Select(s => s!).ToList();
        var after = before.Select(s => Map(s, changes)).Where(s => s is not null).Select(s => s!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (before.SequenceEqual(after)) return Edit.None;
        node[key!] = new JsonArray(after.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
        return Edit.Changed;
    }

    private static Edit EditArray(JsonObject node, string name, Func<JsonObject, Edit> edit)
    {
        if (Property(node, name, out var key) is not JsonArray array) return Edit.None;
        var changed = false;
        var kept = new JsonArray();
        foreach (var item in array.ToList())
        {
            array.Remove(item);
            if (item is not JsonObject obj) { kept.Add(item); continue; }
            var result = edit(obj);
            if (result == Edit.Drop) { changed = true; continue; }
            changed |= result == Edit.Changed;
            kept.Add(obj);
        }

        node[key!] = kept;
        return changed ? Edit.Changed : Edit.None;
    }
}
