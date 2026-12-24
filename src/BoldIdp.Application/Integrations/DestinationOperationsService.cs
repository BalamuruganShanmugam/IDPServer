namespace BoldIdp.Application.Integrations;

using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;

/// <param name="HostKey">SFTP: the key the server showed.</param>
public sealed record DestinationOperationResult(bool Success, string Message, string? HostKey = null, SftpHostKeyStatus? HostKeyProblem = null);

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

    /// <summary>The schema types of the sample document, so a database sample gets typed columns like a real delivery.</summary>
    private static readonly IReadOnlyDictionary<string, string?> SampleTypes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["invoiceDate"] = FieldFormatter.DateType,
        ["netAmount"] = FieldFormatter.NumberType,
        ["taxAmount"] = FieldFormatter.NumberType,
        ["totalAmount"] = FieldFormatter.NumberType,
    };

    private readonly IRestDestinationDispatcher _rest;
    private readonly IDatabaseDestinationDispatcher _db;
    private readonly ISftpDestinationDispatcher _sftp;
    private readonly BoldIdp.Application.Exports.IExportMappingResolver? _schemas;

    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    private readonly BoldIdp.Domain.IDocumentStorageService? _storage;
    private readonly BoldIdp.Application.Abstractions.Viewer.IViewerPdfConverter? _pdfConverter;

    public DestinationOperationsService(IRestDestinationDispatcher rest, IDatabaseDestinationDispatcher db, ISftpDestinationDispatcher sftp,
        BoldIdp.Application.Exports.IExportMappingResolver? schemas = null,
        BoldIdp.Domain.IDocumentRepository? documents = null,
        BoldIdp.Domain.IDocumentStorageService? storage = null,
        BoldIdp.Application.Abstractions.Viewer.IViewerPdfConverter? pdfConverter = null)
    {
        _rest = rest;
        _db = db;
        _sftp = sftp;
        _schemas = schemas;
        _documents = documents;
        _storage = storage;
        _pdfConverter = pdfConverter;
    }

    /// <summary>The document's original file as PDF bytes: PDFs as stored, images converted; null when it cannot be read or is another type.</summary>
    private async Task<byte[]?> OriginalPdfAsync(Guid documentId, CancellationToken ct)
    {
        if (_documents is null || _storage is null) return null;
        var document = await _documents.GetByIdAsync(documentId, ct);
        if (document is null) return null;

        byte[] bytes;
        var stream = await _storage.OpenReadAsync(documentId, ct);
        if (stream is not null)
        {
            await using (stream)
            {
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct);
                bytes = buffer.ToArray();
            }
        }
        else
        {
            bytes = document.ContentBytes;
        }

        if (bytes.Length == 0) return null;
        if (string.Equals(document.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)) return bytes;
        return _pdfConverter is not null && BoldIdp.Application.Abstractions.Viewer.ViewerPdfContent.RequiresConversion(document.ContentType)
            ? _pdfConverter.TryConvert(documentId, bytes, document.ContentType)?.PdfBytes
            : null;
    }

    /// <summary>
    /// The database conversion of every field of a schema, keyed by dotted path ("totalAmount", "LineItems.Amount"): numbers, dates and
    /// yes/no values are written typed, text as reviewed. Empty when the schema package cannot be found.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>> SchemaTypesAsync(string? schemaName, CancellationToken ct)
    {
        var types = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (_schemas is null || string.IsNullOrWhiteSpace(schemaName)) return types;
        var package = (await _schemas.ResolveAsync(schemaName, ct)).Package;
        if (package is null) return types;
        void Walk(IEnumerable<BoldIdp.Domain.SchemaPackages.FieldDefinition> fields, string prefix)
        {
            foreach (var f in fields)
            {
                var path = prefix.Length == 0 ? f.Name : $"{prefix}.{f.Name}";
                types[path] = FieldFormatter.TypeFor(f.DataType);
                Walk(f.Children, path);
            }
        }

        Walk(package.Schema.Fields, string.Empty);
        return types;
    }

    /// <summary>
    /// Two database destinations must not write one table: every approved document goes to every destination, so they would add the
    /// same document twice (someone else's table) or replace each other's rows (a Bold IDP table). Returns the message shown, or null. Tables are compared by database type, server, database, schema and name, ignoring case.
    /// </summary>
    public static string? TableClash(string configJson, IEnumerable<(string Name, string ConfigJson)> others)
    {
        var mine = WrittenTables(ParseConfig(configJson));
        if (mine.Count == 0) return null;
        foreach (var (name, json) in others)
        {
            var shared = WrittenTables(ParseConfig(json)).Intersect(mine, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (shared is null) continue;
            return "Same database already added in the destination. Two destinations writing one table would duplicate or replace each other's rows: Choose another database.";
        }

        return null;
    }

    /// <summary>The tables a database destination writes: "type|server|database|schema|table" for each schema's main and child tables.</summary>
    private static HashSet<string> WrittenTables(Dictionary<string, string> c)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var where = $"{Get(c, "dbType", "SQL Server")}|{Get(c, "server").Trim()}|{Get(c, "database").Trim()}|{Get(c, "schema", "dbo").Trim()}|";
        void Add(Dictionary<string, string> m)
        {
            var main = Get(m, "table").Trim();
            if (main.Length > 0) tables.Add(where + main);
            Dictionary<string, ChildTableSetting> children;
            try { children = JsonSerializer.Deserialize<Dictionary<string, ChildTableSetting>>(Get(m, "childTables", "{}"), JsonSerializerOptions.Web) ?? new(); }
            catch (JsonException) { children = new(); }
            foreach (var child in children.Values)
                if (!string.IsNullOrWhiteSpace(child.Table)) tables.Add(where + child.Table.Trim());
        }

        Dictionary<string, Dictionary<string, JsonElement>> mappings;
        try { mappings = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, JsonElement>>>(Get(c, "schemaMappings", "{}")) ?? new(); }
        catch (JsonException) { mappings = new(); }
        if (mappings.Count == 0)
        {
            Add(c);
            return tables;
        }

        foreach (var entry in mappings.Values)
            Add(entry.ToDictionary(p => p.Key, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? string.Empty : p.Value.ToString()));
        return tables;
    }

    /// <summary>A table of the schema (inside groups too) and its own columns: it is exported to a child table.</summary>
    public sealed record SchemaTableSource(string Path, IReadOnlyList<string> Columns);

    /// <summary>The schema's tables, found the way the destination wizard finds them (tables at any depth, through groups).</summary>
    public async Task<IReadOnlyList<SchemaTableSource>> SchemaTablesAsync(string? schemaName, CancellationToken ct)
    {
        if (_schemas is null || string.IsNullOrWhiteSpace(schemaName)) return [];
        var package = (await _schemas.ResolveAsync(schemaName, ct)).Package;
        return package is null ? [] : TablesOf(package.Schema);
    }

    /// <summary>Every table of a schema with its columns, by path.</summary>
    public static IReadOnlyList<SchemaTableSource> TablesOf(BoldIdp.Domain.SchemaPackages.SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var tables = new List<SchemaTableSource>();
        void Walk(IEnumerable<BoldIdp.Domain.SchemaPackages.FieldDefinition> fields, string prefix)
        {
            foreach (var f in fields)
            {
                var path = prefix.Length == 0 ? f.Name : $"{prefix}.{f.Name}";
                if (f.DataType == BoldIdp.Domain.SchemaPackages.FieldDataType.Table)
                {
                    tables.Add(new SchemaTableSource(path, f.Children
                        .Where(c => c.DataType is not (BoldIdp.Domain.SchemaPackages.FieldDataType.Table or BoldIdp.Domain.SchemaPackages.FieldDataType.Object))
                        .Select(c => c.Name).ToList()));
                }
                else if (f.DataType == BoldIdp.Domain.SchemaPackages.FieldDataType.Object)
                {
                    Walk(f.Children.Where(c => c.DataType is BoldIdp.Domain.SchemaPackages.FieldDataType.Table or BoldIdp.Domain.SchemaPackages.FieldDataType.Object), path);
                }
            }
        }

        Walk(schema.Fields, string.Empty);
        return tables;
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

    public static SftpTarget SftpTargetFrom(Dictionary<string, string> c, bool recordFirstHostKey = false) => new(
        Get(c, "host"), int.TryParse(Get(c, "port", "22"), out var p) ? p : 22, Get(c, "authType", "SSH Key"),
        Get(c, "username"), Get(c, "secret"), Get(c, "destDir"),
        string.IsNullOrEmpty(Get(c, "passphrase")) ? null : Get(c, "passphrase"),
        string.Equals(Get(c, "createFolderIfMissing"), "true", StringComparison.OrdinalIgnoreCase), Get(c, SftpHostKeys.ConfigKey), recordFirstHostKey);

    /// <summary>Save-time check of an SFTP destination folder; creates it only when the destination's "createFolderIfMissing" setting is on.</summary>
    public async Task<DestinationOperationResult> EnsureSftpFolderAsync(Guid tenantId, string configJson, CancellationToken ct, bool recordFirstHostKey = false)
    {
        var s = await _sftp.EnsureFolderAsync(tenantId, SftpTargetFrom(ParseConfig(configJson), recordFirstHostKey), ct);
        return new DestinationOperationResult(s.Success, s.Message, s.HostKey, s.HostKeyProblem);
    }

    public async Task<DestinationOperationResult> TestAsync(Guid tenantId, IntegrationDestinationType type, string configJson, CancellationToken ct, bool recordFirstHostKey = false)
    {
        var c = ParseConfig(configJson);
        switch (type)
        {
            case IntegrationDestinationType.SqlDatabase:
                var d = await _db.TestAsync(tenantId, DbTarget(c), ct);
                return new DestinationOperationResult(d.Success, d.Message);
            case IntegrationDestinationType.SFTP:
                var s = await _sftp.TestAsync(tenantId, SftpTargetFrom(c, recordFirstHostKey), ct);
                return new DestinationOperationResult(s.Success, s.Message, s.HostKey, s.HostKeyProblem);
            case IntegrationDestinationType.RESTWebhook:
                if (string.IsNullOrWhiteSpace(Get(c, "url"))) return new DestinationOperationResult(false, "Enter an endpoint URL.");
                Dictionary<string, string> testHeaders;
                try { testHeaders = JsonSerializer.Deserialize<Dictionary<string, string>>(Get(c, "headers", "{}")) ?? new(); }
                catch (JsonException) { return new DestinationOperationResult(false, "Custom headers must be valid JSON."); }
                var rt = await _rest.TestAsync(tenantId, new RestTestRequest(Get(c, "url"), Get(c, "authType", "None"), Get(c, "secret"),
                    testHeaders, Get(c, "tokenUrl"), Get(c, "clientId")), ct);
                return new DestinationOperationResult(rt.Success, rt.Message);
            default:
                return new DestinationOperationResult(false, $"Testing {type} is not supported here.");
        }
    }

    public async Task<DestinationOperationResult> SampleAsync(Guid tenantId, IntegrationDestinationType type, string configJson, CancellationToken ct, string? samplePayloadJson = null, string? schemaName = null)
    {
        var c = ParseConfig(configJson);
        // REST and SFTP send what the wizard previews: the chosen document's payload (or the fixed sample) through the field mapping.
        IReadOnlyDictionary<string, object?> sample = SampleDocument;
        if (!string.IsNullOrWhiteSpace(samplePayloadJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(samplePayloadJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object) sample = BoldIdp.Application.Exports.StructuredPayload.ToTree(doc.RootElement);
            }
            catch (JsonException)
            {
                return new DestinationOperationResult(false, "The sample payload is not valid JSON.");
            }
        }

        var mapped = PayloadFieldMapper.Apply(sample, PayloadFieldMapper.Resolve(c, schemaName));
        switch (type)
        {
            case IntegrationDestinationType.RESTWebhook:
                Dictionary<string, string> headers;
                try { headers = JsonSerializer.Deserialize<Dictionary<string, string>>(Get(c, "headers", "{}")) ?? new(); }
                catch (JsonException) { return new DestinationOperationResult(false, "Custom headers must be valid JSON."); }
                var r = await _rest.SendAsync(tenantId, new RestDeliveryRequest(Get(c, "url"), Get(c, "method", "POST"), Get(c, "format", "JSON"),
                    Get(c, "authType", "None"), Get(c, "secret"), headers, mapped, Get(c, "tokenUrl"), Get(c, "clientId")), ct);
                return new DestinationOperationResult(r.Success, r.Message);
            case IntegrationDestinationType.SqlDatabase:
                {
                    // A database sample is a dry run of a real delivery: the same tables, checks and conversions, rolled back at the end,
                    // so it never leaves sample rows or tables behind.
                    var json = string.IsNullOrWhiteSpace(samplePayloadJson) ? JsonSerializer.Serialize(SampleDocument) : samplePayloadJson;
                    using var sampleDoc = JsonDocument.Parse(json);
                    var resolved = ResolveSchemaMapping(c, schemaName);
                    var types = string.IsNullOrWhiteSpace(samplePayloadJson) ? SampleTypes : await SchemaTypesAsync(schemaName, ct);
                    var sampleTables = string.IsNullOrWhiteSpace(samplePayloadJson) ? [] : await SchemaTablesAsync(schemaName, ct);
                    var d = await _db.WriteAsync(tenantId, DbTarget(resolved), BuildWrite(resolved, sampleDoc.RootElement.Clone(), types, null, dryRun: true, sampleTables), ct);
                    return new DestinationOperationResult(d.Success, d.Message);
                }
            case IntegrationDestinationType.SFTP:
                var s = await _sftp.SendAsync(tenantId, new SftpDeliveryRequest(SftpTargetFrom(c), Get(c, "format", "JSON"),
                    Get(c, "namingPattern", "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}"), "Invoice", "SAMPLE", false, mapped, null), ct);
                return new DestinationOperationResult(s.Success, s.Message, s.HostKey, s.HostKeyProblem);
            default:
                return new DestinationOperationResult(false, $"Sending a sample to {type} is not supported here.");
        }
    }

    /// <summary>Delivers one stored payload snapshot to a saved destination. The export job id is the idempotency key for REST.</summary>
    public async Task<DestinationOperationResult> DeliverAsync(Guid tenantId, IntegrationDestinationType type, string configJson, string payloadJson, Guid exportJobId, Guid documentId, CancellationToken ct, string? schemaName = null, string? savedMapping = null)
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

        IReadOnlyDictionary<string, object?> payload = BoldIdp.Application.Exports.StructuredPayload.ToTree(root);

        // The export's own mapping, when it has one: names do not change under an export that waits or is retried.
        var c = ExportMappingSnapshot.Overlay(type, ParseConfig(configJson), savedMapping, schemaName);
        if (type == IntegrationDestinationType.SqlDatabase) c = ResolveSchemaMapping(c, schemaName);
        // REST and SFTP: the destination's field mapping for the document's schema renames and drops fields; values go as reviewed.
        else payload = PayloadFieldMapper.Apply(payload, PayloadFieldMapper.Resolve(c, schemaName));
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
                {
                    // Values are written typed by the schema type of their field (numbers, dates, yes/no), text as reviewed. The document id
                    // lets a re-export replace the document's earlier rows in tables Bold IDP manages.
                    var types = await SchemaTypesAsync(schemaName, ct);
                    // Line items of a schema table nobody set up go to a table of their own rather than nowhere.
                    var tables = await SchemaTablesAsync(schemaName, ct);
                    var d = await _db.WriteAsync(tenantId, DbTarget(c), BuildWrite(c, root, types, documentId.ToString(), dryRun: false, tables), ct);
                    return new DestinationOperationResult(d.Success, d.Message);
                }
            case IntegrationDestinationType.SFTP:
                var includePdf = string.Equals(Get(c, "includeOriginalPdf", "false"), "true", StringComparison.OrdinalIgnoreCase);
                var originalPdf = includePdf ? await OriginalPdfAsync(documentId, ct) : null;
                // A saved destination without a key trusts the key of its first connection; the caller records it.
                var s = await _sftp.SendAsync(tenantId, new SftpDeliveryRequest(SftpTargetFrom(c, recordFirstHostKey: true), Get(c, "format", "JSON"),
                    Get(c, "namingPattern", "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}"), "Document", documentId.ToString("N"), includePdf, payload, originalPdf), ct);
                return new DestinationOperationResult(s.Success, s.Message, s.HostKey, s.HostKeyProblem);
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

        // No mapping for this schema: a new table named after it, created on first delivery. An existing table of that name that Bold
        // IDP does not manage is not touched (the delivery stops and asks for a mapping).
        resolved["table"] = UniqueColumnName(schemaName, new HashSet<string>());
        foreach (var key in new[] { "mode", "expectExisting", "columnMap", "columnNames", "columnFormats", "childTables", "excludedFields" }) resolved.Remove(key);
        return resolved;
    }

    private static Dictionary<string, string> ParseMap(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(raw) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>Older settings chose "Create tables automatically" ("mode": "create"); new settings have no mode.</summary>
    private static bool LegacyCreate(Dictionary<string, string> c) => Get(c, "mode") == "create";

    /// <summary>Older "Use existing tables" settings, or a table the user mapped as an existing table.</summary>
    private static bool ExpectsExisting(Dictionary<string, string> c) => Get(c, "mode") == "existing" || Get(c, "expectExisting") == "true";

    /// <summary>
    /// Everything one delivery writes. The main table holds the document's single values (ABBYY); each configured schema table and group
    /// goes to its own child table.
    /// </summary>
    internal static DatabaseWrite BuildWrite(Dictionary<string, string> c, JsonElement root, IReadOnlyDictionary<string, string?>? types, string? documentId, bool dryRun, IReadOnlyList<SchemaTableSource>? tables = null)
    {
        var text = Get(c, "dbType") == "PostgreSQL" ? "varchar(500)" : "nvarchar(500)";
        var main = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.EnumerateObject().Where(p => p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)))
            main[p.Name] = ScalarOf(p.Value);
        var columns = MapColumns(c, main.Keys, text, types);
        var expectExisting = ExpectsExisting(c);
        var table = new DatabaseTableWrite(Get(c, "table"), columns, [main], CreateIfMissing: !expectExisting, LegacyManaged: LegacyCreate(c) && !expectExisting);
        return new DatabaseWrite(table, BuildChildren(c, root, text, types, tables), documentId, dryRun);
    }

    /// <summary>A column whose value conversion and created type follow the schema type of its field.</summary>
    private static ColumnMapping Column(string source, string target, string? conversion, bool pg, string textType) =>
        new(source, target, FieldFormatter.SqlTypeFor(conversion, pg, textType), false, conversion);

    private static string? TypeOf(IReadOnlyDictionary<string, string?>? types, string path) =>
        types is null ? null : types.TryGetValue(path, out var t) ? t : types.FirstOrDefault(x => Normalize(x.Key) == Normalize(path)).Value;

    private static HashSet<string> ParseList(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(StringComparer.OrdinalIgnoreCase);
        try { return new HashSet<string>((JsonSerializer.Deserialize<List<string>>(raw) ?? new()).Select(Normalize), StringComparer.OrdinalIgnoreCase); }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>
    /// The columns of the main table, in field order. A field the user mapped to a column is written there (Explicit); any other
    /// included field gets its own name made safe (not Explicit), which only a table Bold IDP manages receives: the dispatcher creates
    /// the column there and leaves it out of any other table. Fields in "excludedFields" are never written.
    /// Older settings: "Create tables automatically" kept chosen names in "columnNames", "Use existing tables" kept them in "columnMap"
    /// and had no excluded fields; only the store of the saved mode is read, so a stale store of the other mode has no effect.
    /// </summary>
    private static List<ColumnMapping> MapColumns(Dictionary<string, string> config, IEnumerable<string> fields, string textType, IReadOnlyDictionary<string, string?>? types = null)
    {
        var pg = Get(config, "dbType") == "PostgreSQL";
        var legacyExisting = Get(config, "mode") == "existing";
        var chosenRaw = LegacyCreate(config) ? Get(config, "columnNames") : Get(config, "columnMap");
        var chosen = ParseMap(chosenRaw).Where(o => !string.IsNullOrWhiteSpace(o.Value))
            .GroupBy(o => Normalize(o.Key)).ToDictionary(g => g.Key, g => g.First().Value.Trim());
        var excluded = legacyExisting ? new HashSet<string>() : ParseList(Get(config, "excludedFields"));
        // The map is keyed by schema field name (invoiceNumber) while the payload may use the extracted name (Invoice Number): match them ignoring case and punctuation.
        var used = new HashSet<string>(chosen.Values, StringComparer.OrdinalIgnoreCase);
        var result = new List<ColumnMapping>();
        foreach (var field in fields.Where(f => !excluded.Contains(Normalize(f))))
        {
            var format = TypeOf(types, field);
            result.Add(chosen.TryGetValue(Normalize(field), out var column)
                ? Column(field, column, format, pg, textType)
                : Column(field, UniqueColumnName(field, used), format, pg, textType) with { Explicit = false });
        }

        return result;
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

    /// <summary>The wizard's default name for a schema table's child table: "Invoice_Processing" + "LineItems" = "Invoice_Processing_LineItems".</summary>
    public static string DefaultChildTableName(string mainTable, string sourcePath)
    {
        static string Safe(string v)
        {
            var n = System.Text.RegularExpressions.Regex.Replace(v.Trim(), "[^A-Za-z0-9_]+", "_").Trim('_');
            if (n.Length == 0) n = "Documents";
            return char.IsDigit(n[0]) ? "F_" + n : n;
        }

        var name = $"{(string.IsNullOrWhiteSpace(mainTable) ? "Documents" : mainTable.Trim())}_{Safe(sourcePath)}";
        return name.Length > 64 ? name[..64] : name;
    }

    /// <summary>One child-table setting of "childTables", keyed by the schema path of the table or group it exports.</summary>
    private sealed record ChildTableSetting(string? Table, string? KeyColumn, Dictionary<string, string>? ColumnMap, List<string>? Excluded = null, bool? ExpectExisting = null);

    /// <summary>
    /// Child tables for one delivery, following ABBYY FlexiCapture database export: every schema table and group configured in
    /// "childTables" goes to its own table, one row per table row (a group is one row), linked to the main row by the document key
    /// (linkField) in the key column. Rows come from the schema-shaped payload (FR-7D.5). A setting with no table name is skipped.
    /// Each listed column that is not excluded is written: to the column the user chose (Explicit), or else to the field's own name made
    /// safe, which only a table Bold IDP manages receives. Column types follow the schema types in <paramref name="types"/>.
    /// </summary>
    internal static IReadOnlyList<DatabaseTableWrite> BuildChildren(Dictionary<string, string> config, JsonElement root, string textType, IReadOnlyDictionary<string, string?>? types = null,
        IReadOnlyList<SchemaTableSource>? tables = null)
    {
        Dictionary<string, ChildTableSetting> settings;
        try { settings = JsonSerializer.Deserialize<Dictionary<string, ChildTableSetting>>(Get(config, "childTables", "{}"), JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { settings = new(); }
        settings = new Dictionary<string, ChildTableSetting>(settings, StringComparer.OrdinalIgnoreCase);

        // A schema table with no setting (a schema never opened in the destination, or a table added later) goes to its own table,
        // named like the wizard names it ("<main table>_<table>"), managed by Bold IDP. A setting with a blank table name still skips it.
        foreach (var source in tables ?? [])
        {
            if (settings.ContainsKey(source.Path)) continue;
            var name = DefaultChildTableName(Get(config, "table"), source.Path);
            settings[source.Path] = new ChildTableSetting(name, null, source.Columns.ToDictionary(c => c, _ => string.Empty, StringComparer.OrdinalIgnoreCase));
        }

        var pg = Get(config, "dbType") == "PostgreSQL";
        var legacyExisting = Get(config, "mode") == "existing";
        var legacyCreate = LegacyCreate(config);
        var linkField = Get(config, "linkField", "invoiceNumber");
        // The key value may be text or a number.
        var linkElement = root.EnumerateObject().FirstOrDefault(p => Normalize(p.Name) == Normalize(linkField)).Value;
        var linkValue = linkElement.ValueKind is JsonValueKind.Undefined or JsonValueKind.Object or JsonValueKind.Array ? null : ScalarOf(linkElement);
        var children = new List<DatabaseTableWrite>();
        foreach (var (source, setting) in settings)
        {
            var table = setting.Table?.Trim() ?? string.Empty;
            if (table.Length == 0) continue;
            // No key column: a table Bold IDP manages links its rows to the document by IdpDocumentId; someone else's table needs one.
            var keyColumn = string.IsNullOrWhiteSpace(setting.KeyColumn) ? null : setting.KeyColumn.Trim();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (keyColumn is not null) used.Add(keyColumn);
            foreach (var chosen in (setting.ColumnMap ?? new()).Values.Where(v => !string.IsNullOrWhiteSpace(v))) used.Add(chosen.Trim());
            var excluded = legacyExisting ? new HashSet<string>() : new HashSet<string>(setting.Excluded ?? new(), StringComparer.OrdinalIgnoreCase);
            var columns = new List<ColumnMapping>();
            foreach (var (field, chosen) in (setting.ColumnMap ?? new()).Where(m => !excluded.Contains(m.Key)))
            {
                var format = TypeOf(types, $"{source}.{field}");
                columns.Add(string.IsNullOrWhiteSpace(chosen)
                    ? Column(field, UniqueColumnName(field, used), format, pg, textType) with { Explicit = false }
                    : Column(field, chosen.Trim(), format, pg, textType));
            }

            if (columns.Count == 0) continue;
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            Collect(root, source.Split('.'), 0, rows);
            var expectExisting = legacyExisting || setting.ExpectExisting == true;
            children.Add(new DatabaseTableWrite(table, columns, rows, CreateIfMissing: !expectExisting, LegacyManaged: legacyCreate && !expectExisting, keyColumn, linkValue));
        }

        return children;
    }

    // Walks the schema path through groups to the table (rows) or group (one row) it names.
    private static void Collect(JsonElement node, string[] path, int at, List<IReadOnlyDictionary<string, object?>> rows)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        var value = node.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, path[at], StringComparison.OrdinalIgnoreCase)).Value;
        if (value.ValueKind == JsonValueKind.Undefined) return;
        if (at < path.Length - 1)
        {
            Collect(value, path, at + 1, rows);
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                rows.Add(Scalars(element));
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            rows.Add(Scalars(value));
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

    /// <summary>The tables of the connection's database schema, so the wizard can offer them by name.</summary>
    public async Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, string configJson, CancellationToken ct) =>
        await _db.ListTablesAsync(tenantId, DbTarget(ParseConfig(configJson)), ct);

    /// <summary>The state of one schema's tables: the main table and every named child table (keyed by schema path).</summary>
    public sealed record DatabaseInspection(DatabaseTableInfo Main, IReadOnlyDictionary<string, DatabaseTableInfo> Children);

    /// <summary>
    /// Reads the main table and child tables of one schema's mapping (the mapping laid over the connection, as delivery does), so the
    /// wizard shows whether each exists, whether Bold IDP manages it, and its columns.
    /// </summary>
    public async Task<DatabaseInspection> InspectAsync(Guid tenantId, string configJson, string? schemaName, CancellationToken ct)
    {
        var c = ResolveSchemaMapping(ParseConfig(configJson), schemaName);
        var target = DbTarget(c);
        var main = await _db.InspectTableAsync(tenantId, target, ct);
        var children = new Dictionary<string, DatabaseTableInfo>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ChildTableSetting> settings;
        try { settings = JsonSerializer.Deserialize<Dictionary<string, ChildTableSetting>>(Get(c, "childTables", "{}"), JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { settings = new(); }
        foreach (var (source, setting) in settings)
        {
            var table = setting.Table?.Trim();
            if (string.IsNullOrWhiteSpace(table)) continue;
            children[source] = await _db.InspectTableAsync(tenantId, target with { Table = table }, ct);
        }

        return new DatabaseInspection(main, children);
    }

    /// <summary>How long a rename waits for running exports, and an export for a rename.</summary>
    public TimeSpan TablesWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Holds the destination's tables: together with other exports, or alone to rename (see <see cref="IDatabaseDestinationDispatcher.HoldTablesAsync"/>).</summary>
    public Task<DestinationTablesHold> HoldTablesAsync(Guid tenantId, string configJson, bool alone, CancellationToken ct) =>
        _db.HoldTablesAsync(tenantId, DbTarget(ParseConfig(configJson)), alone, TablesWait, ct);

    /// <summary>Applies structure changes the user confirmed (manage an existing table, rename a managed table or column).</summary>
    public async Task<DestinationOperationResult> ApplyDatabaseChangesAsync(Guid tenantId, string configJson, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken ct)
    {
        if (changes.Count == 0) return new DestinationOperationResult(true, "No changes.");
        var r = await _db.ApplyChangesAsync(tenantId, DbTarget(ParseConfig(configJson)), changes, ct);
        return new DestinationOperationResult(r.Success, r.Message);
    }
}
