namespace BoldIdp.Application.Integrations;

using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;

public sealed record DestinationOperationResult(bool Success, string Message);

/// <summary>Runs connection tests, sample sends and column discovery for REST, Database and SFTP destinations.</summary>
public sealed class DestinationOperationsService
{
    public static readonly IReadOnlyDictionary<string, object?> SampleDocument = new Dictionary<string, object?>
    {
        ["invoiceNumber"] = "INV-SAMPLE-001",
        ["invoiceDate"] = "2026-01-15",
        ["vendorName"] = "Sample Vendor Ltd",
        ["currency"] = "USD",
        ["netAmount"] = 100.00m,
        ["taxAmount"] = 10.00m,
        ["totalAmount"] = 110.00m,
    };

    private readonly IRestDestinationDispatcher _rest;
    private readonly IDatabaseDestinationDispatcher _db;
    private readonly ISftpDestinationDispatcher _sftp;

    public DestinationOperationsService(IRestDestinationDispatcher rest, IDatabaseDestinationDispatcher db, ISftpDestinationDispatcher sftp)
    {
        _rest = rest;
        _db = db;
        _sftp = sftp;
    }

    public static Dictionary<string, string> ParseConfig(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString())
                : new Dictionary<string, string>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    private static string Get(Dictionary<string, string> c, string key, string fallback = "") => c.TryGetValue(key, out var v) ? v : fallback;

    public static DatabaseTarget DbTarget(Dictionary<string, string> c) => new(
        Get(c, "dbType", "SQL Server"), Get(c, "server"), Get(c, "database"), Get(c, "user"), Get(c, "secret"),
        string.IsNullOrWhiteSpace(Get(c, "schema")) ? (Get(c, "dbType", "SQL Server") == "PostgreSQL" ? "public" : "dbo") : Get(c, "schema"), Get(c, "table"),
        Get(c, "authMode") == "windows" && Get(c, "dbType", "SQL Server") != "PostgreSQL", Get(c, "trustServerCertificate") == "true");

    public static SftpTarget SftpTargetFrom(Dictionary<string, string> c) => new(
        Get(c, "host"), int.TryParse(Get(c, "port", "22"), out var p) ? p : 22, Get(c, "authType", "SSH Key"),
        Get(c, "username"), Get(c, "secret"), Get(c, "destDir"));

    public async Task<DestinationOperationResult> TestAsync(Guid tenantId, IntegrationDestinationType type, string configJson, CancellationToken ct)
    {
        var c = ParseConfig(configJson);
        switch (type)
        {
            case IntegrationDestinationType.SqlDatabase:
                var d = await _db.TestAsync(tenantId, DbTarget(c), ct);
                return new DestinationOperationResult(d.Success, d.Message);
            case IntegrationDestinationType.SFTP:
                var s = await _sftp.TestAsync(tenantId, SftpTargetFrom(c), ct);
                return new DestinationOperationResult(s.Success, s.Message);
            case IntegrationDestinationType.RESTWebhook:
                return string.IsNullOrWhiteSpace(Get(c, "url"))
                    ? new DestinationOperationResult(false, "Enter an endpoint URL.")
                    : new DestinationOperationResult(true, "The endpoint is configured. Use Send sample to check it end to end.");
            default:
                return new DestinationOperationResult(false, $"Testing {type} is not supported here.");
        }
    }

    public async Task<DestinationOperationResult> SampleAsync(Guid tenantId, IntegrationDestinationType type, string configJson, CancellationToken ct)
    {
        var c = ParseConfig(configJson);
        switch (type)
        {
            case IntegrationDestinationType.RESTWebhook:
                Dictionary<string, string> headers;
                try { headers = JsonSerializer.Deserialize<Dictionary<string, string>>(Get(c, "headers", "{}")) ?? new(); }
                catch (JsonException) { return new DestinationOperationResult(false, "Custom headers must be valid JSON."); }
                var r = await _rest.SendAsync(tenantId, new RestDeliveryRequest(Get(c, "url"), Get(c, "method", "POST"), Get(c, "format", "JSON"),
                    Get(c, "authType", "None"), Get(c, "secret"), headers, SampleDocument, Get(c, "tokenUrl"), Get(c, "clientId")), ct);
                return new DestinationOperationResult(r.Success, r.Message);
            case IntegrationDestinationType.SqlDatabase:
                var cols = Get(c, "mode") == "existing" && !string.IsNullOrWhiteSpace(Get(c, "columnMap"))
                    ? MapColumns(c, SampleDocument.Keys, Get(c, "dbType") == "PostgreSQL" ? "varchar(500)" : "nvarchar(500)")
                    : SampleDocument.Keys.Select(k => new ColumnMapping(k, k, k.EndsWith("Amount") ? "decimal(18,2)" : "nvarchar(200)", k == "invoiceNumber")).ToList();
                if (Get(c, "dbType") == "PostgreSQL" && Get(c, "mode") != "existing") cols = cols.Select(x => x with { Type = x.Type.StartsWith("nvarchar") ? "varchar(200)" : "numeric(18,2)" }).ToList();
                var d = await _db.InsertAsync(tenantId, DbTarget(c), cols, SampleDocument, ct, Get(c, "addMissingColumns") == "true");
                return new DestinationOperationResult(d.Success, d.Message);
            case IntegrationDestinationType.SFTP:
                var s = await _sftp.SendAsync(tenantId, new SftpDeliveryRequest(SftpTargetFrom(c), Get(c, "format", "JSON"),
                    Get(c, "namingPattern", "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}"), "Invoice", "SAMPLE", false, SampleDocument, null), ct);
                return new DestinationOperationResult(s.Success, s.Message);
            default:
                return new DestinationOperationResult(false, $"Sending a sample to {type} is not supported here.");
        }
    }

    /// <summary>Delivers one stored payload snapshot to a saved destination. The export job id is the idempotency key for REST.</summary>
    public async Task<DestinationOperationResult> DeliverAsync(Guid tenantId, IntegrationDestinationType type, string configJson, string payloadJson, Guid exportJobId, Guid documentId, CancellationToken ct, string? schemaName = null)
    {
        // FR-7D.5: the payload is shaped like the schema; REST and SFTP send it with its nesting, the database splits it into tables.
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new DestinationOperationResult(false, "The payload must be a JSON object.");
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new DestinationOperationResult(false, "The payload is not valid JSON.");
        }

        var payload = BoldIdp.Application.Exports.StructuredPayload.ToTree(root);

        var c = ParseConfig(configJson);
        if (type == IntegrationDestinationType.SqlDatabase) c = ResolveSchemaMapping(c, schemaName);
        switch (type)
        {
            case IntegrationDestinationType.RESTWebhook:
                Dictionary<string, string> headers;
                try { headers = JsonSerializer.Deserialize<Dictionary<string, string>>(Get(c, "headers", "{}")) ?? new(); }
                catch (JsonException) { return new DestinationOperationResult(false, "Custom headers must be valid JSON."); }
                headers["Idempotency-Key"] = exportJobId.ToString();
                var r = await _rest.SendAsync(tenantId, new RestDeliveryRequest(Get(c, "url"), Get(c, "method", "POST"), Get(c, "format", "JSON"),
                    Get(c, "authType", "None"), Get(c, "secret"), headers, payload, Get(c, "tokenUrl"), Get(c, "clientId")), ct);
                return new DestinationOperationResult(r.Success, r.Message);
            case IntegrationDestinationType.SqlDatabase:
                var text = Get(c, "dbType") == "PostgreSQL" ? "varchar(500)" : "nvarchar(500)";
                // ABBYY: the main table holds the document's single values; tables, groups and multiple-items fields go to child tables.
                var main = payload.Where(p => p.Value is null or string).ToDictionary(p => p.Key, p => p.Value);
                var cols = MapColumns(c, main.Keys, text);
                var d = await _db.InsertAsync(tenantId, DbTarget(c), cols, main, ct, Get(c, "addMissingColumns") == "true", BuildChildren(c, root, text));
                return new DestinationOperationResult(d.Success, d.Message);
            case IntegrationDestinationType.SFTP:
                var s = await _sftp.SendAsync(tenantId, new SftpDeliveryRequest(SftpTargetFrom(c), Get(c, "format", "JSON"),
                    Get(c, "namingPattern", "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}"), "Document", documentId.ToString("N"), false, payload, null), ct);
                return new DestinationOperationResult(s.Success, s.Message);
            default:
                return new DestinationOperationResult(false, $"Delivery to {type} is not supported here.");
        }
    }

    /// <summary>
    /// One database connection serves every document schema. "schemaMappings" holds one table mapping per schema; the mapping of the
    /// document's schema is laid over the connection settings. A schema with no mapping gets its own new table named after it.
    /// </summary>
    public static Dictionary<string, string> ResolveSchemaMapping(Dictionary<string, string> config, string? schemaName)
    {
        if (!config.TryGetValue("schemaMappings", out var raw) || string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(schemaName)) return config;
        Dictionary<string, JsonElement> all;
        try { all = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw) ?? new(); }
        catch (JsonException) { return config; }

        var resolved = new Dictionary<string, string>(config);
        var hit = all.FirstOrDefault(m => Normalize(m.Key) == Normalize(schemaName));
        if (hit.Key is not null && hit.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in hit.Value.EnumerateObject())
                resolved[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
            return resolved;
        }

        resolved["mode"] = "create";
        resolved["table"] = UniqueColumnName(schemaName, new HashSet<string>());
        foreach (var key in new[] { "columnMap", "columnNames", "columnFormats", "childTables" }) resolved.Remove(key);
        return resolved;
    }

    private static Dictionary<string, string> ParseMap(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(raw) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static ColumnMapping Column(string source, string target, string? format, bool pg, string textType) =>
        new(source, target, FieldFormatter.SqlTypeFor(format, pg, textType), false, string.IsNullOrWhiteSpace(format) ? null : format);

    /// <summary>Uses the saved columnMap (source field to table column) in Existing Table mode; otherwise every field maps to a column of the same name. columnFormats holds per-field formats.</summary>
    private static List<ColumnMapping> MapColumns(Dictionary<string, string> config, IEnumerable<string> fields, string textType)
    {
        var pg = Get(config, "dbType") == "PostgreSQL";
        var formats = ParseMap(Get(config, "columnFormats"));
        string? FormatOf(string k) => formats.FirstOrDefault(x => Normalize(x.Key) == Normalize(k)).Value;
        var raw = Get(config, "columnMap");
        var fieldList = fields.ToList();
        if (Get(config, "mode") == "existing" && !string.IsNullOrWhiteSpace(raw))
        {
            // The map is keyed by schema field name (invoiceNumber) while the payload uses the extracted name (Invoice Number): match them ignoring case and punctuation.
            var byKey = fieldList.GroupBy(Normalize).ToDictionary(g => g.Key, g => g.First());
            return ParseMap(raw).Where(m => !string.IsNullOrWhiteSpace(m.Value) && byKey.ContainsKey(Normalize(m.Key)))
                .Select(m => Column(byKey[Normalize(m.Key)], m.Value, FormatOf(m.Key), pg, textType)).ToList();
        }

        // New table: a column name chosen by the user wins, otherwise the field name is made safe.
        var overrides = ParseMap(Get(config, "columnNames")).Where(o => !string.IsNullOrWhiteSpace(o.Value))
            .GroupBy(o => Normalize(o.Key)).ToDictionary(g => g.Key, g => g.First().Value.Trim());
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return fieldList.Select(k => Column(k, UniqueColumnName(overrides.TryGetValue(Normalize(k), out var chosen) ? chosen : k, used), FormatOf(k), pg, textType)).ToList();
    }

    private static string Normalize(string name) => System.Text.RegularExpressions.Regex.Replace(name, "[^A-Za-z0-9]", string.Empty).ToLowerInvariant();

    /// <summary>Turns a field name such as "Invoice Number" or "Amount (2)" into a safe column name (Invoice_Number, Amount_2), unique within the table.</summary>
    public static string UniqueColumnName(string field, ISet<string> used)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(field.Trim(), "[^A-Za-z0-9_]+", "_").Trim('_');
        if (name.Length == 0 || char.IsDigit(name[0])) name = "F_" + name;
        if (name.Length > 60) name = name[..60];
        var candidate = name;
        for (var i = 2; !used.Add(candidate); i++) candidate = $"{name}_{i}";
        return candidate;
    }

    /// <summary>
    /// One child-table setting of "childTables", keyed by the schema path of the table, group or multiple-items field it exports.
    /// ItemColumn: for a repeating group, the column that receives each row's item number; for a table or list inside a repeating
    /// group, the item number of the group item the row belongs to, so child rows link to their parent item (ABBYY nesting).
    /// </summary>
    private sealed record ChildTableSetting(string? Table, string? KeyColumn, Dictionary<string, string>? ColumnMap, Dictionary<string, string>? Formats, string? ItemColumn = null);

    private const string ItemSource = "\u0001item";

    /// <summary>
    /// Child tables for one delivery, following ABBYY FlexiCapture database export: every schema table, group and multiple-items field
    /// configured in "childTables" goes to its own table, one row per table row, group item or value, linked to the main row by the
    /// document key (linkField) in the key column. Rows come from the schema-shaped payload (FR-7D.5); a source inside a repeating
    /// group collects the rows of every item. A setting with no table name or no mapped column is skipped.
    /// </summary>
    internal static IReadOnlyList<DatabaseChildTable> BuildChildren(Dictionary<string, string> config, JsonElement root, string textType)
    {
        Dictionary<string, ChildTableSetting> settings;
        try { settings = JsonSerializer.Deserialize<Dictionary<string, ChildTableSetting>>(Get(config, "childTables", "{}"), JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { settings = new(); }

        var pg = Get(config, "dbType") == "PostgreSQL";
        var linkField = Get(config, "linkField", "invoiceNumber");
        var linkValue = root.EnumerateObject().FirstOrDefault(p => Normalize(p.Name) == Normalize(linkField)).Value is { ValueKind: JsonValueKind.String } lv ? lv.GetString() : null;
        var children = new List<DatabaseChildTable>();
        foreach (var (source, setting) in settings)
        {
            var table = setting.Table?.Trim() ?? string.Empty;
            var map = (setting.ColumnMap ?? new()).Where(m => !string.IsNullOrWhiteSpace(m.Value)).ToDictionary(m => m.Key, m => m.Value.Trim());
            if (table.Length == 0 || map.Count == 0) continue;
            var formats = setting.Formats ?? new();
            var columns = map.Select(m => Column(m.Key, m.Value, formats.TryGetValue(m.Key, out var f) ? f : null, pg, textType)).ToList();
            var itemColumn = setting.ItemColumn?.Trim();
            if (!string.IsNullOrEmpty(itemColumn)) columns.Add(new ColumnMapping(ItemSource, itemColumn, pg ? "integer" : "int", false));

            var rows = new List<IReadOnlyDictionary<string, object?>>();
            Collect(root, source.Split('.'), 0, null, rows);
            var keyColumn = string.IsNullOrWhiteSpace(setting.KeyColumn) ? "DocumentKey" : setting.KeyColumn.Trim();
            children.Add(new DatabaseChildTable(table, keyColumn, linkValue, columns, rows));
        }

        return children;
    }

    // Walks the schema path; an array before the last segment is a repeating group, whose items are walked one by one.
    private static void Collect(JsonElement node, string[] path, int at, int? item, List<IReadOnlyDictionary<string, object?>> rows)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        var value = node.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, path[at], StringComparison.OrdinalIgnoreCase)).Value;
        if (value.ValueKind == JsonValueKind.Undefined) return;
        var leaf = path[at];
        if (at < path.Length - 1)
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                var n = 0;
                foreach (var element in value.EnumerateArray()) Collect(element, path, at + 1, ++n, rows);
            }
            else
            {
                Collect(value, path, at + 1, item, rows);
            }

            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var n = 0;
            foreach (var element in value.EnumerateArray())
            {
                n++;
                // A repeating group's rows are its items; a table or list inside a repeating group carries its parent item.
                var row = element.ValueKind == JsonValueKind.Object ? Scalars(element) : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [leaf] = ScalarOf(element) };
                row[ItemSource] = item ?? n;
                rows.Add(row);
            }
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var row = Scalars(value);
            row[ItemSource] = item;
            rows.Add(row);
        }
        else if (value.ValueKind != JsonValueKind.Null)
        {
            rows.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [leaf] = ScalarOf(value), [ItemSource] = item });
        }
    }

    private static Dictionary<string, object?> Scalars(JsonElement obj) =>
        obj.EnumerateObject().Where(p => p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            .ToDictionary(p => p.Name, p => ScalarOf(p.Value), StringComparer.OrdinalIgnoreCase);

    private static object? ScalarOf(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Null => null,
        _ => v.ToString(),
    };


    public async Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, string configJson, CancellationToken ct) =>
        await _db.DiscoverColumnsAsync(tenantId, DbTarget(ParseConfig(configJson)), ct);
}
