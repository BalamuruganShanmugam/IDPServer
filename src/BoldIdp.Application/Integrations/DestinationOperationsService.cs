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
        Dictionary<string, object?> payload;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new DestinationOperationResult(false, "The payload must be a JSON object.");
            payload = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)(p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Null => null,
                _ => p.Value.ToString(),
            }));
        }
        catch (JsonException)
        {
            return new DestinationOperationResult(false, "The payload is not valid JSON.");
        }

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
                var cols = MapColumns(c, payload.Keys, text);
                var d = await _db.InsertAsync(tenantId, DbTarget(c), cols, payload, ct, Get(c, "addMissingColumns") == "true", BuildChild(c, payload, text));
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
        foreach (var key in new[] { "columnMap", "columnNames", "columnFormats", "lineItemsTable", "lineItemsKey", "lineItemsMap", "lineItemsFormats" }) resolved.Remove(key);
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

    /// <summary>Builds the line-items child table from the lineItems field when a line-items table is configured.</summary>
    private static DatabaseChildTable? BuildChild(Dictionary<string, string> config, IReadOnlyDictionary<string, object?> payload, string textType)
    {
        var table = Get(config, "lineItemsTable").Trim();
        if (table.Length == 0) return null;
        var map = ParseMap(Get(config, "lineItemsMap"));
        if (map.Count == 0) return null;
        var pg = Get(config, "dbType") == "PostgreSQL";
        var formats = ParseMap(Get(config, "lineItemsFormats"));
        var linkField = Get(config, "linkField", "invoiceNumber");
        var linkColumn = Get(config, "lineItemsKey", "DocumentKey");
        var columns = map.Where(m => !string.IsNullOrWhiteSpace(m.Value))
            .Select(m => Column(m.Key, m.Value, formats.TryGetValue(m.Key, out var f) ? f : null, pg, textType)).ToList();

        var rows = ReadJsonRows(payload);
        if (rows.Count == 0) rows = ReadRepeatedRows(payload, map.Keys);

        payload.TryGetValue(linkField, out var linkValue);
        return new DatabaseChildTable(table, linkColumn, linkValue, columns, rows);
    }

    /// <summary>Shape 1: a "lineItems" field holding a JSON array of objects.</summary>
    private static List<IReadOnlyDictionary<string, object?>> ReadJsonRows(IReadOnlyDictionary<string, object?> payload)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var lineKey = payload.Keys.FirstOrDefault(k => k.Equals("lineItems", StringComparison.OrdinalIgnoreCase));
        if (lineKey is not null && payload[lineKey] is string json && json.TrimStart().StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
                {
                    rows.Add(item.EnumerateObject().ToDictionary(p => p.Name, p => (object?)(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString())));
                }
            }
            catch (JsonException)
            {
                // A malformed line-items value is skipped; the header row is still delivered.
            }
        }

        return rows;
    }

    /// <summary>
    /// Shape 2: repeated fields numbered by the extractor ("Description", "Description (2)", ...). The n-th occurrence of every line item
    /// field forms row n, so a row keeps the values the document gave in the same position.
    /// </summary>
    private static List<IReadOnlyDictionary<string, object?>> ReadRepeatedRows(IReadOnlyDictionary<string, object?> payload, IEnumerable<string> fields)
    {
        var lookup = new Dictionary<string, object?>(payload, StringComparer.OrdinalIgnoreCase);
        var fieldList = fields.ToList();
        var count = 0;
        foreach (var f in fieldList)
        {
            var n = 0;
            while (lookup.ContainsKey(ExtractedFieldKey(f, n + 1))) n++;
            count = Math.Max(count, n);
        }

        var rows = new List<IReadOnlyDictionary<string, object?>>();
        for (var i = 1; i <= count; i++)
        {
            var row = new Dictionary<string, object?>();
            foreach (var f in fieldList)
            {
                row[f] = lookup.TryGetValue(ExtractedFieldKey(f, i), out var v) ? v : null;
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string ExtractedFieldKey(string name, int occurrence) => BoldIdp.Domain.ExtractedFieldNaming.KeyFor(name, occurrence);

    public async Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, string configJson, CancellationToken ct) =>
        await _db.DiscoverColumnsAsync(tenantId, DbTarget(ParseConfig(configJson)), ct);
}
