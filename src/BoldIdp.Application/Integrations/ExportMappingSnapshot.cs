using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Integrations;

/// <summary>
/// The part of a destination's settings that decides names: the field rules of one schema (REST, SFTP) or its table mapping (database).
/// Each export keeps a copy, so a later rename in the schema does not change an export that waits or is retried. It holds no address and
/// no secret; those always come from the destination as it is now.
/// </summary>
public static class ExportMappingSnapshot
{
    private static readonly string[] DatabaseKeys = ["mode", "expectExisting", "table", "columnMap", "columnNames", "columnFormats", "childTables", "excludedFields", "linkField"];

    /// <param name="schema">The schema the export's values follow. Its line-item tables without a setting of their own are saved too.</param>
    public static string Take(IntegrationDestinationType type, string configJson, string? schemaName, SchemaDefinition? schema = null)
    {
        var config = DestinationOperationsService.ParseConfig(configJson);
        var saved = new JsonObject();
        if (type == IntegrationDestinationType.SqlDatabase)
        {
            var resolved = DestinationOperationsService.ResolveSchemaMapping(config, schemaName);
            foreach (var key in DatabaseKeys)
                if (resolved.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) saved[key] = ParseValue(value);
            return schema is null ? saved.ToJsonString()
                : AddLineItemTables(saved.ToJsonString(), DestinationOperationsService.TablesOf(schema).ToDictionary(t => t.Path, t => t.Columns, StringComparer.OrdinalIgnoreCase));
        }

        var rules = new JsonObject();
        foreach (var (path, rule) in PayloadFieldMapper.Resolve(config, schemaName))
            rules[path] = JsonSerializer.SerializeToNode(rule, JsonSerializerOptions.Web);
        saved[PayloadFieldMapper.ConfigKey] = rules;
        return saved.ToJsonString();
    }

    /// <summary>The destination's settings with the saved mapping in place of its own. Without a saved mapping they are unchanged.</summary>
    public static Dictionary<string, string> Overlay(IntegrationDestinationType type, Dictionary<string, string> config, string? saved, string? schemaName)
    {
        if (string.IsNullOrWhiteSpace(saved) || JsonNode.Parse(saved) is not JsonObject mapping) return config;
        var result = new Dictionary<string, string>(config);
        if (type == IntegrationDestinationType.SqlDatabase)
        {
            result.Remove("schemaMappings");
            foreach (var key in DatabaseKeys) result.Remove(key);
            foreach (var (key, value) in mapping)
                result[key] = value is JsonValue v && v.TryGetValue<string>(out var text) ? text : value?.ToJsonString() ?? string.Empty;
            return result;
        }

        result[PayloadFieldMapper.ConfigKey] = new JsonObject { [schemaName ?? string.Empty] = mapping[PayloadFieldMapper.ConfigKey]?.DeepClone() ?? new JsonObject() }.ToJsonString();
        return result;
    }

    /// <summary>
    /// A person changed the destination's settings. When that changed the mapping, the exports that failed for good take the corrected one,
    /// so Retry can deliver them. Exports still on their way keep the mapping they had.
    /// </summary>
    public static async Task CorrectFailedAsync(IExportJobRepository jobs, string destinationId, IntegrationDestinationType type, string beforeJson, string afterJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        foreach (var schema in (await jobs.UnfinishedAsync(destinationId, ct)).GroupBy(j => j.SchemaId, StringComparer.OrdinalIgnoreCase))
        {
            var before = Take(type, beforeJson, schema.Key);
            var after = Take(type, afterJson, schema.Key);
            if (before == after) continue;
            await jobs.SaveMissingMappingAsync(destinationId, schema.Key, before, ct);
            foreach (var job in schema.Where(j => j.Status == ExportStatus.FailedPermanent))
                await jobs.ReplaceMappingAsync(job.Id, Merge(job.MappingSnapshot ?? before, before, after), ct);
        }
    }

    /// <summary>
    /// The corrected mapping, plus the saved entries the person did not touch because a rename had already moved them: they are in the
    /// saved mapping but not in the settings before the edit. The export's payload still uses those old field names.
    /// </summary>
    private static string Merge(string saved, string before, string after) =>
        Merge(JsonNode.Parse(saved) as JsonObject, JsonNode.Parse(before) as JsonObject, (JsonObject)JsonNode.Parse(after)!).ToJsonString();

    private static JsonObject Merge(JsonObject? saved, JsonObject? before, JsonObject after)
    {
        var result = (JsonObject)after.DeepClone();
        foreach (var (key, value) in saved ?? [])
        {
            if (after[key] is JsonObject inner && value is JsonObject savedInner) result[key] = Merge(savedInner, before?[key] as JsonObject, inner);
            else if (!after.ContainsKey(key) && before?.ContainsKey(key) != true) result[key] = value?.DeepClone();
        }

        return result;
    }

    /// <summary>
    /// A person renamed tables or columns on the destination screen: the exports still on their way write to the renamed ones. Exports that
    /// failed for good take the whole corrected mapping (<see cref="CorrectFailedAsync"/>).
    /// </summary>
    public static async Task FollowRenamesAsync(IExportJobRepository jobs, string destinationId, IntegrationDestinationType type, string beforeJson,
        IReadOnlyList<Abstractions.DatabaseSchemaChange> changes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(changes);
        var columns = changes.Where(c => c is { Kind: "renameColumn", From: not null, To: not null }).Select(c => new ColumnRename(c.Table, c.From!, c.To!, c.From!)).ToList();
        var tables = changes.Where(c => c is { Kind: "renameTable", From: not null, To: not null }).ToList();
        if (columns.Count + tables.Count == 0) return;
        foreach (var schema in (await jobs.UnfinishedAsync(destinationId, ct)).GroupBy(j => j.SchemaId, StringComparer.OrdinalIgnoreCase))
        {
            var before = Take(type, beforeJson, schema.Key);
            await jobs.SaveMissingMappingAsync(destinationId, schema.Key, before, ct);
            foreach (var job in schema.Where(j => j.Status != ExportStatus.FailedPermanent))
                await jobs.ReplaceMappingAsync(job.Id, RenameColumns(RenameTables(job.MappingSnapshot ?? before, tables), columns), ct);
        }
    }

    private static string RenameTables(string saved, IReadOnlyList<Abstractions.DatabaseSchemaChange> renames)
    {
        if (renames.Count == 0 || JsonNode.Parse(saved) is not JsonObject mapping) return saved;
        foreach (var setting in (mapping["childTables"] as JsonObject ?? []).Select(c => c.Value).OfType<JsonObject>().Append(mapping).ToList())
            if (renames.FirstOrDefault(r => SameTable(setting, r.From!)) is { } rename) setting["table"] = rename.To;
        return mapping.ToJsonString();
    }

    /// <summary>
    /// Writes down the line-item tables that have no setting of their own, with the names and columns they are written with
    /// (<paramref name="tables"/>: columns by schema path). Without it a rename in the schema would silently change their columns.
    /// </summary>
    public static string AddLineItemTables(string saved, IReadOnlyDictionary<string, IReadOnlyList<string>> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (tables.Count == 0 || JsonNode.Parse(saved) is not JsonObject mapping
            || mapping["mode"]?.ToString() == "existing" || string.Equals(mapping["expectExisting"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase)) return saved;
        var children = mapping["childTables"] as JsonObject ?? new JsonObject();
        foreach (var (path, columns) in tables)
        {
            if (children.Any(c => string.Equals(c.Key, path, StringComparison.OrdinalIgnoreCase))) continue;
            children[path] = new JsonObject
            {
                ["table"] = DestinationOperationsService.DefaultChildTableName(mapping["table"]?.ToString() ?? string.Empty, path),
                ["columnMap"] = new JsonObject(columns.Select(c => KeyValuePair.Create<string, JsonNode?>(c, string.Empty))),
            };
        }

        mapping["childTables"] = children;
        return mapping.ToJsonString();
    }

    /// <summary>The saved mapping after its columns were renamed in the database: the export's fields keep their old names but are written to the renamed columns.</summary>
    public static string RenameColumns(string saved, IReadOnlyList<ColumnRename> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        if (JsonNode.Parse(saved) is not JsonObject mapping) return saved;
        foreach (var rename in renames)
        {
            if (SameTable(mapping, rename.Table))
            {
                var store = (string?)mapping["mode"] == "create" ? "columnNames" : "columnMap";
                if (mapping[store] is not JsonObject map) mapping[store] = map = new JsonObject();
                // A field without a chosen column is not listed: it was written to a column of its own name.
                if (!RenameIn(map, rename)) map[rename.Field] = rename.To;
            }

            foreach (var (_, child) in mapping["childTables"] as JsonObject ?? [])
                if (child is JsonObject setting && SameTable(setting, rename.Table) && setting["columnMap"] is JsonObject map) RenameIn(map, rename);
        }

        return mapping.ToJsonString();
    }

    private static bool SameTable(JsonObject mapping, string table) =>
        mapping["table"] is JsonValue v && v.TryGetValue<string>(out var name) && string.Equals(name.Trim(), table, StringComparison.OrdinalIgnoreCase);

    private static bool RenameIn(JsonObject map, ColumnRename rename)
    {
        var key = map.Select(m => m.Key).FirstOrDefault(k => string.Equals(DestinationSchemaReconciler.EffectiveColumn(k, map[k]), rename.From, StringComparison.OrdinalIgnoreCase));
        if (key is null) return false;
        map[key] = rename.To;
        return true;
    }

    private static JsonNode? ParseValue(string value)
    {
        if (value.TrimStart() is not ['{' or '[', ..]) return value;
        try { return JsonNode.Parse(value); }
        catch (JsonException) { return value; }
    }
}
