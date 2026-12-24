using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.Integrations;

/// <summary>The updated configuration of one destination after a schema change, and what changed, in words.</summary>
/// <param name="ColumnRenames">Columns that still have the old name of a renamed field, in tables Bold IDP may manage (the caller checks the database).</param>
public sealed record DestinationReconcileResult(string ConfigJson, IReadOnlyList<string> Notes, bool Changed, IReadOnlyList<ColumnRename>? ColumnRenames = null);

/// <summary>A database column that can be renamed with its field: <paramref name="Field"/> is the field's old path.</summary>
public sealed record ColumnRename(string Table, string From, string To, string Field);

/// <summary>
/// Keeps a destination's per-schema mapping in step with a schema change:
/// <list type="bullet">
/// <item>REST and SFTP: rules move with a renamed field, so a name a person chose stays; without one, new exports use the field's new
/// name (0001). Exports already created keep their own mapping (<see cref="ExportMappingSnapshot"/>). A removed field's rules are dropped.</item>
/// <item>Database: the column map, excluded fields, child-table settings and the key field move with a renamed field; for a table
/// Bold IDP creates, a renamed field keeps writing to its old column (pinned), unless the person confirmed that the column is renamed too
/// (0001). A removed field's settings are dropped and its column
/// stays in the table with its data.</item>
/// </list>
/// Pure: the caller saves the result.
/// </summary>
public static partial class DestinationSchemaReconciler
{
    public static DestinationReconcileResult Reconcile(IntegrationDestinationType type, string configJson, string schemaName, IReadOnlyList<SchemaFieldChange> changes,
        IReadOnlyList<ColumnRename>? renamed = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        JsonObject config;
        try { config = JsonNode.Parse(string.IsNullOrWhiteSpace(configJson) ? "{}" : configJson) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new DestinationReconcileResult(configJson, [], false); }

        var notes = new List<string>();
        var renames = new List<ColumnRename>();
        var changed = type switch
        {
            IntegrationDestinationType.RESTWebhook or IntegrationDestinationType.SFTP => ReconcilePayload(config, schemaName, changes, notes),
            IntegrationDestinationType.SqlDatabase => ReconcileDatabase(config, schemaName, changes, notes, renames, renamed ?? []),
            _ => false,
        };
        return new DestinationReconcileResult(changed ? config.ToJsonString() : configJson, notes, changed, renames);
    }

    /// <summary>
    /// The settings of a database destination with the line-item tables a rename touches written down, when they had no setting yet (the
    /// schema was never opened in the destination, or the table was added later). They keep their table and columns, so a rename in them is
    /// asked about like any other. <paramref name="tables"/> are those of the changed schema. Added: the columns by the table's old path.
    /// </summary>
    public static (string ConfigJson, IReadOnlyDictionary<string, IReadOnlyList<string>> Added) WithLineItemTables(string configJson, string schemaName,
        IReadOnlyList<SchemaFieldChange> changes, IReadOnlyList<DestinationOperationsService.SchemaTableSource> tables)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(tables);
        var written = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var renames = changes.Where(c => c is { Kind: SchemaFieldChangeKind.Renamed, NewPath: not null }).OrderByDescending(c => c.NewPath!.Length).ToList();
        JsonObject? config;
        try { config = JsonNode.Parse(string.IsNullOrWhiteSpace(configJson) ? "{}" : configJson) as JsonObject; }
        catch (JsonException) { return (configJson, written); }
        // Older settings have one mapping for every schema: a table cannot be written down for one of them.
        if (renames.Count == 0 || config?.ContainsKey("schemaMappings") != true) return (configJson, written);

        static bool Under(string path, string parent) => path.StartsWith(parent + ".", StringComparison.OrdinalIgnoreCase);
        static bool Equal(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        string Before(string path) => renames.FirstOrDefault(r => Equal(path, r.NewPath!) || Under(path, r.NewPath!)) is { } r ? r.Path + path[r.NewPath!.Length..] : path;
        bool IsNew(string path) => changes.Any(c => c.Kind == SchemaFieldChangeKind.Added && (Equal(path, c.Path) || Under(path, c.Path)));

        var all = ReadObject(config, "schemaMappings");
        var key = FindKey(all, schemaName);
        var entry = key is not null && all[key] is JsonObject found ? (JsonObject)found.DeepClone()
            : new JsonObject { ["table"] = DestinationOperationsService.UniqueColumnName(schemaName, new HashSet<string>()) };
        if (Str(entry, "table") is null && Str(config, "table") is { } table) entry["table"] = table;
        var children = ReadObject(entry, "childTables");
        foreach (var source in tables.Where(t => !IsNew(t.Path) && renames.Any(r => Equal(t.Path, r.NewPath!) || Under(t.Path, r.NewPath!) || Under(r.NewPath!, t.Path))))
        {
            var old = Before(source.Path);
            if (children.Any(c => Equal(c.Key, old))) continue;
            // A column that came from another table is listed under the name it has now.
            written[old] = source.Columns.Where(c => !IsNew($"{source.Path}.{c}")).Select(c => Before($"{source.Path}.{c}") is var was && Under(was, old) ? was[(old.Length + 1)..] : c).ToList();
        }

        if (written.Count == 0) return (configJson, written);
        entry["childTables"] = children;
        var updated = (JsonObject)JsonNode.Parse(ExportMappingSnapshot.AddLineItemTables(entry.ToJsonString(), written))!;
        if (updated["childTables"] is not JsonObject added || added.Count == children.Count) return (configJson, new Dictionary<string, IReadOnlyList<string>>());
        updated["childTables"] = added.ToJsonString();
        all[key ?? schemaName] = updated;
        config["schemaMappings"] = all.ToJsonString();
        return (config.ToJsonString(), written);
    }

    // ---- REST and SFTP -----------------------------------------------------------------------------------------

    private static bool ReconcilePayload(JsonObject config, string schemaName, IReadOnlyList<SchemaFieldChange> changes, List<string> notes)
    {
        var all = ReadObject(config, PayloadFieldMapper.ConfigKey);
        var key = FindKey(all, schemaName);
        // A detached copy, so it can be put back under the schema key.
        var rules = key is not null && all[key] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
        var changed = false;

        foreach (var change in changes)
        {
            switch (change.Kind)
            {
                case SchemaFieldChangeKind.Renamed:
                    changed |= MoveKeys(rules, change.Path, change.NewPath!);
                    var rule = rules[change.NewPath!] as JsonObject;
                    var chosen = rule?["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) && !string.IsNullOrWhiteSpace(n) ? n : null;
                    notes.Add(rule?["exclude"] is JsonValue ev && ev.TryGetValue<bool>(out var ex) && ex
                        ? $"{change.Path} renamed to {change.NewPath}; still left out."
                        : chosen is not null
                            ? $"{change.Path} renamed to {change.NewPath}; still sent as \"{chosen}\"."
                            : $"{change.Path} renamed to {change.NewPath}; new exports send it as \"{Leaf(change.NewPath!)}\".");
                    break;
                case SchemaFieldChangeKind.Removed:
                    changed |= DropKeys(rules, change.Path);
                    notes.Add($"{change.Path} is no longer sent.");
                    break;
                case SchemaFieldChangeKind.Added:
                    notes.Add($"{change.Path} is new and will be sent.");
                    break;
            }
        }

        if (!changed) return false;
        if (rules.Count > 0) all[key ?? schemaName] = rules;
        else if (key is not null) all.Remove(key);
        config[PayloadFieldMapper.ConfigKey] = all.ToJsonString();
        return true;
    }

    // ---- Database ----------------------------------------------------------------------------------------------

    private static bool ReconcileDatabase(JsonObject config, string schemaName, IReadOnlyList<SchemaFieldChange> changes, List<string> notes,
        List<ColumnRename> renames, IReadOnlyList<ColumnRename> confirmed)
    {
        // One connection serves every schema; "schemaMappings" holds one mapping per schema. An older configuration without it is
        // itself the mapping. A schema with no mapping writes to a new table named after it.
        var perSchema = config.ContainsKey("schemaMappings");
        var all = perSchema ? ReadObject(config, "schemaMappings") : null;
        var key = all is null ? null : FindKey(all, schemaName);
        JsonObject entry;
        var created = false;
        if (!perSchema) entry = config;
        else if (key is not null && all![key] is JsonObject found) entry = found;
        else
        {
            entry = new JsonObject { ["table"] = DestinationOperationsService.UniqueColumnName(schemaName, new HashSet<string>()) };
            created = true;
        }

        // A table Bold IDP creates (not one mapped as an existing table). Older settings had a mode: "create" kept chosen names in
        // "columnNames", "existing" in "columnMap"; new settings have no mode and keep them in "columnMap".
        var mode = Str(entry, "mode") ?? Str(config, "mode");
        var isCreate = mode != "existing" && (Str(entry, "expectExisting") ?? Str(config, "expectExisting")) != "true";
        var legacyCreate = mode == "create";
        var table = Str(entry, "table") ?? Str(config, "table") ?? schemaName;
        var columnNames = ReadMap(entry, "columnNames");
        var columnFormats = ReadMap(entry, "columnFormats");
        var columnMap = ReadMap(entry, "columnMap");
        var excluded = ReadList(entry, "excludedFields");
        var children = ReadObject(entry, "childTables");
        var changed = false;
        // A table another schema of this destination writes too keeps its columns; so does the one table of older settings, which every schema shares.
        var sharedTables = perSchema
            ? all!.Where(p => !ReferenceEquals(p.Value, entry)).SelectMany(p => p.Value is JsonObject o ? TablesOf(o) : []).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        // The column a renamed field is written to from now on: its old column, or the new name once the person confirmed the rename.
        string ColumnAfter(string tableName, string column, SchemaFieldChange change, bool written, IEnumerable<string> otherColumns)
        {
            var from = DestinationOperationsService.UniqueColumnName(Leaf(change.Path), new HashSet<string>());
            var to = DestinationOperationsService.UniqueColumnName(Leaf(change.NewPath!), new HashSet<string>());
            if (!written || sharedTables?.Contains(tableName) != false || !column.Equals(from, StringComparison.OrdinalIgnoreCase)
                || from.Equals(to, StringComparison.OrdinalIgnoreCase) || otherColumns.Contains(to, StringComparer.OrdinalIgnoreCase)) return column;
            var rename = new ColumnRename(tableName, column, to, change.Path);
            renames.Add(rename);
            return confirmed.Contains(rename) ? to : column;
        }

        // Columns before the table they are in: a table renamed together with its columns is still found under its old name.
        foreach (var change in changes.OrderByDescending(c => c.Kind is SchemaFieldChangeKind.Renamed or SchemaFieldChangeKind.Removed ? c.Path.Count(ch => ch == '.') : -1))
        {
            var child = ChildOf(children, change.Path);
            switch (change.Kind)
            {
                case SchemaFieldChangeKind.Renamed when child is { } c:
                    {
                        var setting = (JsonObject)children[c.Source]!;
                        var newLeaf = Leaf(change.NewPath!);
                        var map = setting["columnMap"] as JsonObject ?? new JsonObject();
                        var oldKey = MatchKey(map, c.Column);
                        var current = oldKey is not null && map[oldKey] is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs : null;
                        if (oldKey is not null) map.Remove(oldKey);
                        var childCreated = isCreate && !(setting["expectExisting"] is JsonValue xv && xv.TryGetValue<bool>(out var xe) && xe);
                        var column = string.IsNullOrWhiteSpace(current) && childCreated ? DestinationOperationsService.UniqueColumnName(c.Column, new HashSet<string>()) : current ?? string.Empty;
                        if (childCreated && column.Length > 0 && Str(setting, "table") is { Length: > 0 } childTable)
                            column = ColumnAfter(childTable.Trim(), column, change, !InArray(setting["excluded"] as JsonArray, c.Column), map.Select(m => EffectiveColumn(m.Key, m.Value)));
                        map[newLeaf] = column;
                        setting["columnMap"] = map;
                        RenameInArray(setting["excluded"] as JsonArray, c.Column, newLeaf);
                        changed = true;
                        notes.Add(column.Length > 0
                            ? $"{change.Path} renamed to {change.NewPath}; {(Same(column, newLeaf) ? string.Empty : "still ")}written to column {column} of {Str(setting, "table")}."
                            : $"{change.Path} renamed to {change.NewPath}.");
                        break;
                    }

                case SchemaFieldChangeKind.Renamed:
                    {
                        // A renamed table or group keeps its child table.
                        var movedChildren = MoveKeys(children, change.Path, change.NewPath!);
                        changed |= movedChildren;
                        if (movedChildren)
                        {
                            notes.Add($"{change.Path} renamed to {change.NewPath}; still written to the same table.");
                            break;
                        }

                        if (change.Path.Contains('.')) break; // a member of a group: carried by the group
                        var fromNames = TakeKey(columnNames, change.Path);
                        var fromMap = TakeKey(columnMap, change.Path);
                        TakeKey(columnFormats, change.Path);
                        var store = legacyCreate ? columnNames : columnMap;
                        var typed = legacyCreate ? fromNames : fromMap;
                        // The column the field was written to before the rename; for a created table a blank name meant the field's own name.
                        var column = !string.IsNullOrWhiteSpace(typed) ? typed!
                            : isCreate ? DestinationOperationsService.UniqueColumnName(change.Path, new HashSet<string>()) : null;
                        if (column is not null && isCreate)
                            column = ColumnAfter(table.Trim(), column, change, !excluded.Any(e => Same(e, change.Path)), store.Values);
                        if (column is not null)
                        {
                            store[change.NewPath!] = column;
                            notes.Add($"{change.Path} renamed to {change.NewPath}; {(Same(column, change.NewPath!) ? string.Empty : "still ")}written to column {column} of {table}.");
                        }
                        else
                        {
                            notes.Add($"{change.Path} renamed to {change.NewPath}.");
                        }

                        if (excluded.RemoveAll(e => Same(e, change.Path)) > 0) excluded.Add(change.NewPath!);
                        if (Same(Str(entry, "linkField") ?? Str(config, "linkField") ?? string.Empty, change.Path)) entry["linkField"] = change.NewPath;
                        changed = true;
                        break;
                    }

                case SchemaFieldChangeKind.Removed when child is { } c:
                    {
                        var setting = (JsonObject)children[c.Source]!;
                        if (setting["columnMap"] is JsonObject map && MatchKey(map, c.Column) is { } k) { map.Remove(k); changed = true; }
                        RenameInArray(setting["excluded"] as JsonArray, c.Column, null);
                        notes.Add($"{change.Path} is no longer written; its column stays in {Str(setting, "table")}.");
                        break;
                    }

                case SchemaFieldChangeKind.Removed:
                    {
                        var droppedTables = children.Where(x => Same(x.Key, change.Path) || x.Key.StartsWith(change.Path + ".", StringComparison.OrdinalIgnoreCase))
                            .Select(x => (x.Key, Table: (x.Value as JsonObject) is { } s ? Str(s, "table") : null)).ToList();
                        foreach (var (k, t) in droppedTables)
                        {
                            children.Remove(k);
                            if (!string.IsNullOrWhiteSpace(t)) notes.Add($"{k} is removed; table {t} is no longer written.");
                        }

                        if (change.Path.Contains('.') && droppedTables.Count == 0) break;
                        changed |= droppedTables.Count > 0;
                        changed |= TakeKey(columnNames, change.Path) is not null;
                        changed |= TakeKey(columnFormats, change.Path) is not null;
                        var column = TakeKey(columnMap, change.Path);
                        changed |= column is not null;
                        changed |= excluded.RemoveAll(e => Same(e, change.Path)) > 0;
                        if (droppedTables.Count == 0)
                            notes.Add(isCreate || !string.IsNullOrWhiteSpace(column)
                                ? $"{change.Path} is no longer written; its column stays in {table}."
                                : $"{change.Path} is no longer written.");
                        if (Same(Str(entry, "linkField") ?? Str(config, "linkField") ?? string.Empty, change.Path))
                            notes.Add($"The key field {change.Path} is removed: choose another key field for child tables.");
                        break;
                    }

                case SchemaFieldChangeKind.TypeChanged when isCreate:
                    notes.Add($"{change.Path} is now {change.NewType}; a column already created keeps its type.");
                    break;

                case SchemaFieldChangeKind.Added when isCreate && !change.Path.Contains('.'):
                    notes.Add($"{change.Path} is new; a column for it is added to {table} on the next delivery.");
                    break;

                case SchemaFieldChangeKind.Added when child is not null:
                    notes.Add(isCreate ? $"{change.Path} is new; a column for it is added on the next delivery." : $"{change.Path} is new and not mapped yet.");
                    // Listed with a blank column: a table Bold IDP manages gets a column of the field's name; another table writes it once a column is chosen.
                    if (children[child.Value.Source] is JsonObject s && s["columnMap"] is JsonObject m && MatchKey(m, child.Value.Column) is null)
                    {
                        m[child.Value.Column] = string.Empty;
                        changed = true;
                    }

                    break;

                case SchemaFieldChangeKind.Added:
                    notes.Add(isCreate && !change.Path.Contains('.') ? $"{change.Path} is new." : $"{change.Path} is new and not mapped yet.");
                    break;
            }
        }

        if (!changed) return false;
        WriteMap(entry, "columnNames", columnNames);
        WriteMap(entry, "columnFormats", columnFormats);
        WriteMap(entry, "columnMap", columnMap);
        if (excluded.Count > 0 || entry.ContainsKey("excludedFields")) entry["excludedFields"] = JsonSerializer.Serialize(excluded.Distinct(StringComparer.OrdinalIgnoreCase));
        if (children.Count > 0 || entry.ContainsKey("childTables")) entry["childTables"] = children.ToJsonString();
        if (perSchema)
        {
            if (created || key is null) all![schemaName] = entry;
            config["schemaMappings"] = all!.ToJsonString();
        }

        return true;
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    /// <summary>The child-table setting a path belongs to: "LineItems.Amount" -> (LineItems, Amount); null for other paths.</summary>
    private static (string Source, string Column)? ChildOf(JsonObject children, string path)
    {
        var source = children.Select(c => c.Key)
            .Where(k => path.StartsWith(k + ".", StringComparison.OrdinalIgnoreCase) && !path[(k.Length + 1)..].Contains('.'))
            .OrderByDescending(k => k.Length).FirstOrDefault();
        return source is null || children[source] is not JsonObject ? null : (source, path[(source.Length + 1)..]);
    }

    private static IEnumerable<string> TablesOf(JsonObject mapping) =>
        ReadObject(mapping, "childTables").Select(c => c.Value is JsonObject s ? Str(s, "table") : null).Append(Str(mapping, "table"))
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim());

    /// <summary>The column a child table's field is written to: the chosen one, or the field's own name made safe.</summary>
    internal static string EffectiveColumn(string field, JsonNode? chosen) =>
        chosen is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : DestinationOperationsService.UniqueColumnName(field, new HashSet<string>());

    private static bool InArray(JsonArray? array, string name) =>
        array?.Any(i => i is JsonValue v && v.TryGetValue<string>(out var s) && Same(s, name)) == true;

    private static string Leaf(string path) => path[(path.LastIndexOf('.') + 1)..];

    private static bool Same(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string name) => NonAlphanumeric().Replace(name, string.Empty).ToLowerInvariant();

    private static string? FindKey(JsonObject obj, string name) => obj.Select(p => p.Key).FirstOrDefault(k => Same(k, name));

    private static string? MatchKey(JsonObject obj, string name) =>
        obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) ?? FindKey(obj, name);

    private static string? Str(JsonObject obj, string name) => obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>A setting stored as a JSON string (as the wizard saves it) or as an object.</summary>
    private static JsonObject ReadObject(JsonObject obj, string name)
    {
        try
        {
            return obj[name] switch
            {
                JsonObject o => (JsonObject)o.DeepClone(),
                JsonValue v when v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) => JsonNode.Parse(s) as JsonObject ?? new JsonObject(),
                _ => new JsonObject(),
            };
        }
        catch (JsonException) { return new JsonObject(); }
    }

    private static Dictionary<string, string> ReadMap(JsonObject obj, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in ReadObject(obj, name)) map[k] = v is JsonValue value && value.TryGetValue<string>(out var s) ? s : v?.ToJsonString() ?? string.Empty;
        return map;
    }

    private static void WriteMap(JsonObject obj, string name, Dictionary<string, string> map)
    {
        if (map.Count == 0 && !obj.ContainsKey(name)) return;
        obj[name] = JsonSerializer.Serialize(map);
    }

    private static List<string> ReadList(JsonObject obj, string name)
    {
        try
        {
            return obj[name] switch
            {
                JsonArray a => a.Select(i => i?.GetValue<string>()).Where(s => s is not null).Select(s => s!).ToList(),
                JsonValue v when v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) => JsonSerializer.Deserialize<List<string>>(s) ?? [],
                _ => [],
            };
        }
        catch (JsonException) { return []; }
    }

    /// <summary>Removes the key matching <paramref name="field"/> (ignoring case and punctuation) and returns its value.</summary>
    private static string? TakeKey(Dictionary<string, string> map, string field)
    {
        var key = map.Keys.FirstOrDefault(k => Same(k, field));
        if (key is null) return null;
        var value = map[key];
        map.Remove(key);
        return value;
    }

    /// <summary>Moves the key equal to <paramref name="from"/> and every key under it ("from.x") to <paramref name="to"/>.</summary>
    private static bool MoveKeys(JsonObject obj, string from, string to)
    {
        var moves = obj.Select(p => p.Key)
            .Where(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(from + ".", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in moves)
        {
            var value = obj[k]?.DeepClone();
            obj.Remove(k);
            obj[to + k[from.Length..]] = value;
        }

        return moves.Count > 0;
    }

    private static bool DropKeys(JsonObject obj, string path)
    {
        var keys = obj.Select(p => p.Key)
            .Where(k => string.Equals(k, path, StringComparison.OrdinalIgnoreCase) || k.StartsWith(path + ".", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) obj.Remove(k);
        return keys.Count > 0;
    }

    private static void RenameInArray(JsonArray? array, string from, string? to)
    {
        if (array is null) return;
        foreach (var item in array.ToList())
        {
            if (item is JsonValue v && v.TryGetValue<string>(out var s) && string.Equals(s, from, StringComparison.OrdinalIgnoreCase))
            {
                var at = array.IndexOf(item);
                array.RemoveAt(at);
                if (to is not null) array.Insert(at, to);
            }
        }
    }

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NonAlphanumeric();
}
