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

        // A mapping whose every entry named removed fields is dropped (an empty mapping is not valid).
        var mappings = package.Mappings
            .Select(m => (Before: m, After: Rewrite(m, node => EditArray(node, "entries", entry => EditString(entry, "schemaField", changes)))))
            .Where(x => x.After is not null && !(x.After.Entries.Count == 0 && x.Before.Entries.Count > 0))
            .Select(x => x.After!).ToList();
        var rules = package.ValidationRules.Select(r => Rewrite(r, node => EditString(node, "fieldName", changes))).Where(r => r is not null).Select(r => r!).ToList();
        var tests = package.Tests.Select(t => Rewrite(t, node => EditStringArray(node, "expectedFields", changes))).Select(t => t!).ToList();
        var classifier = Rewrite(package.Classifier, node => EditArray(node, "classificationFields", field => EditString(field, "fieldName", changes)))!;
        var schema = package.Schema;
        var (businessRules, _) = ReconcileRules(schema.Rules, changes);
        if (!ReferenceEquals(businessRules, schema.Rules)) schema = new SchemaDefinition(schema.SchemaName, schema.DocumentType, schema.Fields, businessRules);

        return new SchemaPackage(package.Metadata, package.DocumentType, package.SchemaName, schema, classifier, package.Documentation,
            mappings, tests, rules, package.TestAssetFiles, package.ReviewSettings);
    }

    /// <summary>
    /// The schema's business rules after a field change: a renamed field is renamed inside rule expressions; a rule that uses a removed
    /// field is removed. Returns the same list when nothing changes, and a sentence per rule that changed.
    /// </summary>
    public static (IReadOnlyList<SchemaRuleDefinition> Rules, IReadOnlyList<string> Notes) ReconcileRules(IReadOnlyList<SchemaRuleDefinition> rules, IReadOnlyList<SchemaFieldChange> changes)
    {
        // Rule expressions name top-level fields only.
        var renamed = changes.Where(c => c.Kind == SchemaFieldChangeKind.Renamed && !c.Path.Contains('.') && c.NewPath is not null && !c.NewPath.Contains('.'))
            .GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().NewPath!, StringComparer.OrdinalIgnoreCase);
        var removed = changes.Where(c => c.Kind == SchemaFieldChangeKind.Removed && !c.Path.Contains('.')).Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (rules.Count == 0 || (renamed.Count == 0 && removed.Count == 0)) return (rules, []);

        var result = new List<SchemaRuleDefinition>();
        var notes = new List<string>();
        var changed = false;
        foreach (var rule in rules)
        {
            var used = FieldNames(rule.Expression).Where(removed.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (used.Count > 0)
            {
                notes.Add($"Rule '{rule.Id}' is removed: it uses {string.Join(", ", used)}.");
                changed = true;
                continue;
            }

            var expression = RenameFields(rule.Expression, renamed);
            if (expression == rule.Expression) { result.Add(rule); continue; }
            notes.Add($"Rule '{rule.Id}' now uses the new field name: {expression}");
            result.Add(new SchemaRuleDefinition(rule.Id, rule.Type, rule.Severity, expression, rule.Message));
            changed = true;
        }

        return (changed ? result : rules, notes);
    }

    // The field names in a rule expression: identifiers outside quoted text that are not function calls.
    private static IEnumerable<string> FieldNames(string expression) =>
        Identifiers(expression).Where(t => !t.IsCall).Select(t => expression.Substring(t.Start, t.Length));

    private static string RenameFields(string expression, IReadOnlyDictionary<string, string> renamed)
    {
        if (renamed.Count == 0) return expression;
        var text = new System.Text.StringBuilder(expression);
        // Right to left, so earlier positions stay valid.
        foreach (var (start, length, isCall) in Identifiers(expression).Reverse())
        {
            if (!isCall && renamed.TryGetValue(expression.Substring(start, length), out var to)) text.Remove(start, length).Insert(start, to);
        }

        return text.ToString();
    }

    private static IEnumerable<(int Start, int Length, bool IsCall)> Identifiers(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c is '\'' or '"')
            {
                var end = s.IndexOf(c, i + 1);
                i = end < 0 ? s.Length : end + 1;
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                var next = i;
                while (next < s.Length && char.IsWhiteSpace(s[next])) next++;
                yield return (start, i - start, next < s.Length && s[next] == '(');
            }
            else if (char.IsDigit(c))
            {
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.')) i++;
            }
            else i++;
        }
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
