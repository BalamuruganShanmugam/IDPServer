using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using MediatR;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>Export descriptor returned to clients (WP-S005R-23). <see cref="DownloadUrl"/> is relative to the API root.</summary>
public sealed record ExportPackageResponse(string DownloadUrl, string FileName, long ContentLength, string ExportId, IReadOnlyList<string> IncludedArtifacts, IReadOnlyList<string> ExcludedArtifacts);

/// <summary>What a valid package would import as. Shown to the user before they confirm.</summary>
public sealed record ImportPackagePreview(
    string DocumentType, string SchemaName, string PackageVersion, string SchemaVersion, int FieldCount, int RuleCount);

/// <summary>Outcome of validating an uploaded package without importing it.</summary>
public sealed record ImportValidationResult(
    bool IsValid,
    IReadOnlyList<SchemaPackageValidationError> Errors,
    IReadOnlyList<SchemaPackageValidationError> Warnings,
    IReadOnlyList<string> Conflicts,
    ImportPackagePreview? Package);

/// <summary>Request shape for JSON-based import/validate: the package as its file set.</summary>
public sealed record ImportPackageRequest(IReadOnlyList<SchemaPackageFile> Files);

public sealed record ImportPackageResponse(SchemaPackageDetailDto Package, IReadOnlyList<SchemaPackageValidationError> Warnings);

/// <summary>A package rendered as its on-disk file set, ready to be zipped.</summary>
public sealed record SchemaPackageExport(string FileName, IReadOnlyList<SchemaPackageFile> Files);

public enum ExportFormat { Zip = 0, Tar = 1, TarGz = 2 }
public enum ExportCompressionLevel { None = 0, Fastest = 1, Optimal = 2, Smallest = 3 }

public sealed record ConfigureExportRequest(
    bool IncludeSchema = true,
    bool IncludeClassifier = true,
    bool IncludeMapping = true,
    bool IncludeValidation = true,
    bool IncludeDocumentation = true,
    bool IncludeTests = true,
    bool IncludeMetadata = true,
    ExportFormat Format = ExportFormat.Zip,
    ExportCompressionLevel CompressionLevel = ExportCompressionLevel.Optimal);

public sealed record ConfigureExportResponse(
    string ExportId,
    long EstimatedSize,
    IReadOnlyList<string> IncludedArtifacts,
    IReadOnlyList<string> ExcludedArtifacts,
    IReadOnlyList<string> ValidationErrors);

public sealed record ValidateExportRequest(ConfigureExportRequest ExportConfiguration);

public sealed record ValidateExportResponse(bool IsValid, IReadOnlyList<string> ValidationErrors, IReadOnlyList<string> ValidationWarnings);

public enum ConflictResolutionStrategy { Fail = 0, Rename = 1, Overwrite = 2, Skip = 3 }
public enum ConflictType { PackageIdExists = 0, PackageNameExists = 1, VersionConflict = 2 }
public enum ConflictResolution { UseExisting = 0, UseNew = 1, RenameNew = 2, Merge = 3 }

public sealed record ConfigureImportRequest(
    bool ImportSchema = true,
    bool ImportClassifier = true,
    bool ImportMapping = true,
    bool ImportValidation = true,
    bool ImportDocumentation = true,
    bool ImportTests = true,
    bool ImportMetadata = true,
    bool OverwriteExisting = false,
    bool ValidateOnly = false,
    ConflictResolutionStrategy ConflictResolution = ConflictResolutionStrategy.Fail);

public sealed record ConfigureImportPackageRequest(ConfigureImportRequest Configuration, IReadOnlyList<SchemaPackageFile> Files);

public sealed record ConfigureImportResponse(
    string ImportId,
    string PackageName,
    string PackageVersion,
    IReadOnlyList<string> AvailableArtifacts,
    IReadOnlyList<string> SelectedArtifacts,
    IReadOnlyList<string> ValidationErrors);

public sealed record AnalyzeImportRequest(IReadOnlyList<SchemaPackageFile> Files, string? FileName = null);

public sealed record AnalyzeImportResponse(
    string PackageName,
    string PackageVersion,
    string PackageDescription,
    IReadOnlyList<string> AvailableArtifacts,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

public sealed record ResolveConflictRequest(ConflictType ConflictType, ConflictResolution Resolution, string? NewPackageId = null);
public sealed record ResolveImportConflictsPackageRequest(IReadOnlyList<SchemaPackageFile> Files, ResolveConflictRequest Request);
public sealed record ImportConflictResponse(bool HasConflicts, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Recommendations);

public sealed record ExportPackageQuery(string PackageId, ConfigureExportRequest? Configuration = null) : IRequest<SchemaPackageExport?>;
public sealed record ConfigureExportQuery(string PackageId, ConfigureExportRequest Configuration) : IRequest<ConfigureExportResponse?>;
public sealed record ValidateExportQuery(string PackageId, ValidateExportRequest Request) : IRequest<ValidateExportResponse?>;
public sealed record ConfigureImportQuery(ConfigureImportPackageRequest Request) : IRequest<ConfigureImportResponse>;
public sealed record AnalyzeImportQuery(AnalyzeImportRequest Request) : IRequest<AnalyzeImportResponse>;
public sealed record ResolveImportConflictsQuery(IReadOnlyList<SchemaPackageFile> Files, ResolveConflictRequest Request) : IRequest<ImportConflictResponse>;
public sealed record ValidateImportQuery(IReadOnlyList<SchemaPackageFile> Files) : IRequest<ImportValidationResult>;

public enum ImportOutcome { Imported = 0, Invalid, Conflict }

public sealed record ImportPackageResult(ImportOutcome Outcome, ImportPackageResponse? Response, ImportValidationResult? Validation, IReadOnlyList<string> Errors);

public sealed record ImportPackageCommand(IReadOnlyList<SchemaPackageFile> Files, bool CanManage, ConfigureImportRequest? Configuration = null) : IRequest<ImportPackageResult>;

/// <summary>Converts between a <see cref="SchemaPackage"/> and its package file set (the layout checked by <see cref="ISchemaPackageValidator"/>).</summary>
public static class SchemaPackageFileSet
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static ConfigureExportRequest NormalizeConfiguration(ConfigureExportRequest? configuration) => configuration ?? new ConfigureExportRequest();

    public static (IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings) ValidateConfiguration(ConfigureExportRequest configuration)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (!Enum.IsDefined(configuration.Format))
            errors.Add("Unsupported export format.");
        if (!Enum.IsDefined(configuration.CompressionLevel))
            errors.Add("Unsupported compression level.");
        if (!configuration.IncludeSchema && !configuration.IncludeClassifier && !configuration.IncludeMapping
            && !configuration.IncludeValidation && !configuration.IncludeDocumentation && !configuration.IncludeTests && !configuration.IncludeMetadata)
            errors.Add("At least one artifact must be included.");

        if (configuration.Format is ExportFormat.Tar or ExportFormat.TarGz)
            errors.Add("Only ZIP export format is currently supported.");

        if (configuration.IncludeTests && !configuration.IncludeDocumentation)
            warnings.Add("Test artifacts are exported without documentation.");

        return (errors, warnings);
    }

    public static IReadOnlyList<SchemaPackageFile> ToFiles(SchemaPackage p, ConfigureExportRequest? configuration = null)
    {
        configuration = NormalizeConfiguration(configuration);

        string J(object o) => JsonSerializer.Serialize(o, Json);
        var files = new List<SchemaPackageFile>();

        if (configuration.IncludeMetadata)
        {
            files.Add(new("package.json", J(new Dictionary<string, object?>
            {
                ["packageId"] = p.PackageId.Value,
                ["packageVersion"] = p.PackageVersion.Value,
                ["schemaVersion"] = p.SchemaVersion.Value,
                ["source"] = p.SchemaSource.ToString(),
                ["documentType"] = p.DocumentType,
                ["schemaName"] = p.SchemaName,
                ["createdDate"] = p.CreatedDate,
                ["updatedDate"] = p.UpdatedDate,
                ["enabled"] = p.Enabled,
                ["description"] = p.Metadata.Description,
                ["category"] = p.Metadata.Category,
                ["tags"] = p.Metadata.Tags,
                ["createdBy"] = p.Metadata.CreatedBy,
                ["updatedBy"] = p.Metadata.UpdatedBy,
                ["sourcePackageId"] = p.Metadata.SourcePackageId?.Value,
                ["duplicationDate"] = p.Metadata.DuplicationDate
            })));
        }

        if (configuration.IncludeSchema) files.Add(new("schema.json", J(p.Schema)));
        if (configuration.IncludeClassifier) files.Add(new("classifier.json", J(p.Classifier)));
        if (configuration.IncludeValidation) files.Add(new("validation.json", J(new ValidationArtifactDefinition(p.ValidationRules, p.ReviewSettings))));
        if (configuration.IncludeTests) files.Add(new("test-assets.json", J(p.TestAssetFiles)));
        if (configuration.IncludeDocumentation) files.Add(new("README.md", p.Documentation.ToMarkdown()));

        if (configuration.IncludeMapping)
            for (var i = 0; i < p.Mappings.Count; i++) files.Add(new($"mappings/mapping-{i + 1:D3}.json", J(p.Mappings[i])));

        if (configuration.IncludeTests)
            for (var i = 0; i < p.Tests.Count; i++) files.Add(new($"tests/test-{i + 1:D3}.json", J(p.Tests[i])));

        return files;
    }

    public static IReadOnlyList<SchemaPackageFile> FilterImportFiles(IReadOnlyList<SchemaPackageFile> files, ConfigureImportRequest? configuration)
    {
        configuration ??= new ConfigureImportRequest();
        var selected = new List<SchemaPackageFile>();

        foreach (var file in files)
        {
            var path = file.Path.Replace('\\', '/');
            var include = path switch
            {
                "package.json" => configuration.ImportMetadata,
                "schema.json" => configuration.ImportSchema,
                "classifier.json" => configuration.ImportClassifier,
                "validation.json" => configuration.ImportValidation,
                "README.md" => configuration.ImportDocumentation,
                "test-assets.json" => configuration.ImportTests,
                _ when path.StartsWith("mappings/", StringComparison.OrdinalIgnoreCase) => configuration.ImportMapping,
                _ when path.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) => configuration.ImportTests,
                _ => false
            };

            if (include) selected.Add(file);
        }

        return selected;
    }

    /// <summary>
    /// Builds a package from a file set that has already passed validation. Identity, source, enabled state and dates are
    /// assigned by the server: the file's own claims about them are not trusted.
    /// </summary>
    public static SchemaPackage FromValidatedFiles(IReadOnlyList<SchemaPackageFile> files, PackageId id, DateTimeOffset now)
    {
        var byPath = files.ToDictionary(f => f.Path.Replace('\\', '/'), f => f.Content, StringComparer.Ordinal);
        using var meta = JsonDocument.Parse(byPath["package.json"]);
        string Str(string name) => meta.RootElement.EnumerateObject()
            .First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value.GetString()!;
        string? OptionalStr(string name) => meta.RootElement.EnumerateObject()
            .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } p
                ? p.Value.GetString()
                : null;
        DateTimeOffset? OptionalDateTimeOffset(string name)
        {
            var prop = meta.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (prop.Value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(prop.Value.GetString(), out var value))
                return value;
            return null;
        }

        IReadOnlyList<string> OptionalStringArray(string name)
        {
            var prop = meta.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (prop.Value.ValueKind != JsonValueKind.Array) return [];
            return prop.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
        }

        T Read<T>(string path) => JsonSerializer.Deserialize<T>(byPath[path], Json)!;
        var schema = JsonSerializer.Deserialize<SchemaDefinition>(SchemaFieldMetadata.FillMissingDataTypes(byPath["schema.json"]), Json)!;
        var mappings = byPath.Keys.Where(p => p.StartsWith("mappings/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(Read<MappingDefinition>).ToList();
        var tests = byPath.Keys.Where(p => p.StartsWith("tests/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(Read<TestDefinition>).ToList();
        var validation = byPath.TryGetValue("validation.json", out var validationFile)
            ? ValidationArtifactDefinition.Parse(JsonDocument.Parse(validationFile).RootElement, Json)
            : new ValidationArtifactDefinition([], ReviewSettingsDefinition.Default);
        var validationRules = validation.Rules;
        var testAssetFiles = byPath.TryGetValue("test-assets.json", out _) ? Read<IReadOnlyList<TestAssetFileDefinition>>("test-assets.json") : [];

        var metadata = new PackageMetadata(id, new PackageVersion(Str("packageVersion")), new SchemaVersion(Str("schemaVersion")),
            now, now, SchemaSource.Imported, true,
            OptionalStr("description") ?? string.Empty,
            OptionalStr("category") ?? string.Empty,
            OptionalStringArray("tags"),
            OptionalStr("createdBy") ?? "import",
            OptionalStr("updatedBy") ?? "import",
            string.IsNullOrWhiteSpace(OptionalStr("sourcePackageId")) ? null : new PackageId(OptionalStr("sourcePackageId")!),
            OptionalDateTimeOffset("duplicationDate"));
        // An import is always custom, so an export of the Document Classifier (or of an older copy of it) comes in as "Other":
        // it is then classified like any other schema, and the built-in package stays the only fallback for unknown documents.
        var fileType = Str("documentType");
        var documentType = PackageRules.CustomDocumentType(fileType);
        if (!string.Equals(documentType, fileType, StringComparison.Ordinal))
        {
            schema = new SchemaDefinition(schema.SchemaName, documentType, schema.Fields, schema.Rules);
            tests = tests.Select(t => PackageRules.DuplicateTest(t, t.ExpectedSchema, fileType, documentType)).ToList();
        }
        // An empty classifier copied from the Document Classifier gets the schema name as a starting keyword (see CustomClassifier).
        var classifier = PackageRules.CustomClassifier(Read<ClassifierDefinition>("classifier.json"), fileType, Str("schemaName"));
        return new SchemaPackage(metadata, documentType, Str("schemaName"), schema, classifier,
            SchemaDocumentation.FromMarkdown(byPath["README.md"]), mappings, tests, validationRules, testAssetFiles, validation.ReviewSettings);
    }

    public static IReadOnlyList<string> IncludedArtifacts(ConfigureExportRequest configuration)
    {
        var included = new List<string>();
        if (configuration.IncludeMetadata) included.Add("metadata");
        if (configuration.IncludeSchema) included.Add("schema");
        if (configuration.IncludeClassifier) included.Add("classifier");
        if (configuration.IncludeMapping) included.Add("mapping");
        if (configuration.IncludeValidation) included.Add("validation");
        if (configuration.IncludeDocumentation) included.Add("documentation");
        if (configuration.IncludeTests) included.Add("tests");
        return included;
    }

    public static IReadOnlyList<string> ExcludedArtifacts(ConfigureExportRequest configuration)
    {
        var all = new[] { "metadata", "schema", "classifier", "mapping", "validation", "documentation", "tests" };
        var included = IncludedArtifacts(configuration).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Where(a => !included.Contains(a)).ToArray();
    }

    public static string ToExportId(ConfigureExportRequest configuration)
    {
        var payload = JsonSerializer.Serialize(configuration, Json);
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload));
    }

    public static bool TryParseExportId(string? exportId, out ConfigureExportRequest configuration)
    {
        configuration = new ConfigureExportRequest();
        if (string.IsNullOrWhiteSpace(exportId)) return true;

        try
        {
            var bytes = Convert.FromBase64String(exportId);
            var parsed = JsonSerializer.Deserialize<ConfigureExportRequest>(System.Text.Encoding.UTF8.GetString(bytes), Json);
            if (parsed is null) return false;
            configuration = parsed;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A file-system-safe download name, for example <c>invoice-1.0.2.zip</c>.</summary>
    public static string FileName(SchemaPackage p)
    {
        var stem = new string(p.DocumentType.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return $"{(stem.Length == 0 ? "package" : stem)}-{p.PackageVersion.Value}.zip";
    }
}

public sealed class ExportPackageQueryHandler : IRequestHandler<ExportPackageQuery, SchemaPackageExport?>
{
    private readonly ISchemaPackageRepository _packages;

    private readonly Microsoft.Extensions.Logging.ILogger<ExportPackageQueryHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;
    private readonly TimeProvider _clock;

    public ExportPackageQueryHandler(ISchemaPackageRepository packages,
        Microsoft.Extensions.Logging.ILogger<ExportPackageQueryHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null, TimeProvider? clock = null)
    { _packages = packages; _logger = logger; _context = context; _clock = clock ?? TimeProvider.System; }

    /// <summary>Archived packages can still be exported (recovery). The export carries the package's real metadata, including its source.</summary>
    public async Task<SchemaPackageExport?> Handle(ExportPackageQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var configuration = SchemaPackageFileSet.NormalizeConfiguration(request.Configuration);
        var (errors, _) = SchemaPackageFileSet.ValidateConfiguration(configuration);
        if (errors.Count > 0) return null;

        var files = SchemaPackageFileSet.ToFiles(record.Package, configuration);
        PackageRules.AuditPackage(_logger, _context, record.Package.PackageId.Value, "Exported", $"files={files.Count}", _clock.GetUtcNow());
        return new SchemaPackageExport(SchemaPackageFileSet.FileName(record.Package), files);
    }
}

public sealed class ConfigureExportQueryHandler : IRequestHandler<ConfigureExportQuery, ConfigureExportResponse?>
{
    private readonly ISchemaPackageRepository _packages;

    public ConfigureExportQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<ConfigureExportResponse?> Handle(ConfigureExportQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var configuration = SchemaPackageFileSet.NormalizeConfiguration(request.Configuration);
        var (errors, _) = SchemaPackageFileSet.ValidateConfiguration(configuration);
        var files = errors.Count == 0 ? SchemaPackageFileSet.ToFiles(record.Package, configuration) : [];
        var estimatedSize = files.Sum(f => f.Content.Length);

        return new ConfigureExportResponse(
            SchemaPackageFileSet.ToExportId(configuration),
            estimatedSize,
            SchemaPackageFileSet.IncludedArtifacts(configuration),
            SchemaPackageFileSet.ExcludedArtifacts(configuration),
            errors);
    }
}

public sealed class ValidateExportQueryHandler : IRequestHandler<ValidateExportQuery, ValidateExportResponse?>
{
    private readonly ISchemaPackageRepository _packages;

    public ValidateExportQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<ValidateExportResponse?> Handle(ValidateExportQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var configuration = SchemaPackageFileSet.NormalizeConfiguration(request.Request.ExportConfiguration);
        var (errors, warnings) = SchemaPackageFileSet.ValidateConfiguration(configuration);

        if (errors.Count == 0)
        {
            var files = SchemaPackageFileSet.ToFiles(record.Package, configuration);
            if (files.Count == 0) errors = ["No exportable artifacts found."];
        }

        return new ValidateExportResponse(errors.Count == 0, errors, warnings);
    }
}

public sealed class ConfigureImportQueryHandler : IRequestHandler<ConfigureImportQuery, ConfigureImportResponse>
{
    public Task<ConfigureImportResponse> Handle(ConfigureImportQuery request, CancellationToken ct)
    {
        var config = request.Request.Configuration;
        var files = request.Request.Files;

        var errors = new List<string>();
        if (!config.ImportSchema && !config.ImportClassifier && !config.ImportMapping && !config.ImportValidation
            && !config.ImportDocumentation && !config.ImportTests && !config.ImportMetadata)
            errors.Add("At least one import artifact must be selected.");
        if (!Enum.IsDefined(config.ConflictResolution))
            errors.Add("Unsupported conflict resolution strategy.");

        var available = DetectArtifacts(files);
        var selected = new List<string>();
        if (config.ImportMetadata) selected.Add("metadata");
        if (config.ImportSchema) selected.Add("schema");
        if (config.ImportClassifier) selected.Add("classifier");
        if (config.ImportMapping) selected.Add("mapping");
        if (config.ImportValidation) selected.Add("validation");
        if (config.ImportDocumentation) selected.Add("documentation");
        if (config.ImportTests) selected.Add("tests");

        var name = string.Empty;
        var version = string.Empty;
        var packageJson = files.FirstOrDefault(f => string.Equals(f.Path, "package.json", StringComparison.OrdinalIgnoreCase));
        if (packageJson is null)
        {
            errors.Add("package.json is required.");
        }
        else
        {
            try
            {
                using var packageMeta = JsonDocument.Parse(packageJson.Content);
                var root = packageMeta.RootElement;
                name = root.TryGetProperty("schemaName", out var schemaName) ? schemaName.GetString() ?? string.Empty : string.Empty;
                version = root.TryGetProperty("packageVersion", out var packageVersion) ? packageVersion.GetString() ?? string.Empty : string.Empty;
            }
            catch (JsonException)
            {
                errors.Add("package.json is not valid JSON.");
            }
        }

        var importId = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config)));
        return Task.FromResult(new ConfigureImportResponse(importId, name, version, available, selected, errors));
    }

    internal static IReadOnlyList<string> DetectArtifacts(IReadOnlyList<SchemaPackageFile> files)
    {
        var paths = files.Select(f => f.Path.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var artifacts = new List<string>();
        if (paths.Contains("package.json")) artifacts.Add("metadata");
        if (paths.Contains("schema.json")) artifacts.Add("schema");
        if (paths.Contains("classifier.json")) artifacts.Add("classifier");
        if (paths.Any(p => p.StartsWith("mappings/", StringComparison.OrdinalIgnoreCase))) artifacts.Add("mapping");
        if (paths.Contains("validation.json")) artifacts.Add("validation");
        if (paths.Contains("README.md")) artifacts.Add("documentation");
        if (paths.Contains("test-assets.json") || paths.Any(p => p.StartsWith("tests/", StringComparison.OrdinalIgnoreCase))) artifacts.Add("tests");
        return artifacts;
    }
}

public sealed class AnalyzeImportQueryHandler : IRequestHandler<AnalyzeImportQuery, AnalyzeImportResponse>
{
    public Task<AnalyzeImportResponse> Handle(AnalyzeImportQuery request, CancellationToken ct)
    {
        var files = request.Request.Files;
        var errors = new List<string>();
        var warnings = new List<string>();

        var packageFile = files.FirstOrDefault(f => string.Equals(f.Path, "package.json", StringComparison.OrdinalIgnoreCase));
        if (packageFile is null)
            return Task.FromResult(new AnalyzeImportResponse(string.Empty, string.Empty, string.Empty, [], [], [], ["package.json is required."]));

        try
        {
            using var json = JsonDocument.Parse(packageFile.Content);
            var root = json.RootElement;
            var packageName = root.TryGetProperty("schemaName", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
            var packageVersion = root.TryGetProperty("packageVersion", out var versionProp) ? versionProp.GetString() ?? string.Empty : string.Empty;
            var description = root.TryGetProperty("description", out var descProp) ? descProp.GetString() ?? string.Empty : string.Empty;

            if (string.IsNullOrWhiteSpace(packageName)) warnings.Add("Schema name is empty.");
            if (string.IsNullOrWhiteSpace(packageVersion)) warnings.Add("Package version is empty.");
            if (!string.IsNullOrWhiteSpace(request.Request.FileName) && !request.Request.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                warnings.Add("Import file name does not end with .zip.");

            var available = ConfigureImportQueryHandler.DetectArtifacts(files);
            var dependencies = available.Contains("mapping") && !available.Contains("schema")
                ? ["mapping requires schema"]
                : Array.Empty<string>();

            return Task.FromResult(new AnalyzeImportResponse(packageName, packageVersion, description, available, dependencies, warnings, errors));
        }
        catch (JsonException)
        {
            return Task.FromResult(new AnalyzeImportResponse(string.Empty, string.Empty, string.Empty, [], [], [], ["package.json is not valid JSON."]));
        }
    }
}

public sealed class ResolveImportConflictsQueryHandler : IRequestHandler<ResolveImportConflictsQuery, ImportConflictResponse>
{
    private readonly ISchemaPackageRepository _packages;

    public ResolveImportConflictsQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<ImportConflictResponse> Handle(ResolveImportConflictsQuery request, CancellationToken ct)
    {
        var validation = request.Files.FirstOrDefault(f => string.Equals(f.Path, "package.json", StringComparison.OrdinalIgnoreCase));
        if (validation is null)
            return new ImportConflictResponse(true, ["package.json is required."], ["Provide a valid package archive."]);

        SchemaPackage package;
        try
        {
            package = SchemaPackageFileSet.FromValidatedFiles(request.Files, new PackageId("preview"), DateTimeOffset.UnixEpoch);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException)
        {
            return new ImportConflictResponse(true, [ex.Message], ["Fix package structure before resolving conflicts."]);
        }

        var existing = await _packages.ListAsync(includeArchived: false, ct);
        var conflicts = new List<string>();
        var recommendations = new List<string>();

        if (existing.Any(x => string.Equals(x.Package.PackageId.Value, package.PackageId.Value, StringComparison.OrdinalIgnoreCase)))
        {
            conflicts.Add("Package id already exists.");
            recommendations.Add(request.Request.ConflictType == ConflictType.PackageIdExists && request.Request.Resolution == ConflictResolution.RenameNew
                ? "Rename will be applied during import."
                : "Choose rename or use existing package.");
        }

        if (PackageRules.NameTaken(existing, package.SchemaName))
        {
            conflicts.Add("Package name already exists.");
            recommendations.Add(request.Request.Resolution == ConflictResolution.UseExisting
                ? "Existing package will be retained."
                : "Use rename or overwrite strategy.");
        }

        var sameVersion = existing.Any(x => string.Equals(x.Package.SchemaName, package.SchemaName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Package.PackageVersion.Value, package.PackageVersion.Value, StringComparison.OrdinalIgnoreCase));
        if (sameVersion)
        {
            conflicts.Add("Version conflict detected.");
            recommendations.Add("Increment package version or choose overwrite.");
        }

        return new ImportConflictResponse(conflicts.Count > 0, conflicts, recommendations);
    }
}

public sealed class ValidateImportQueryHandler : IRequestHandler<ValidateImportQuery, ImportValidationResult>
{
    private readonly ISchemaPackageValidator _validator;
    private readonly ISchemaPackageRepository _packages;

    public ValidateImportQueryHandler(ISchemaPackageValidator validator, ISchemaPackageRepository packages) { _validator = validator; _packages = packages; }

    public async Task<ImportValidationResult> Handle(ValidateImportQuery request, CancellationToken ct)
    {
        var validation = _validator.Validate(request.Files, isImport: true);
        if (!validation.IsValid) return new ImportValidationResult(false, validation.Errors, validation.Warnings, [], null);

        var package = SchemaPackageFileSet.FromValidatedFiles(request.Files, new PackageId("preview"), DateTimeOffset.UnixEpoch);
        var conflicts = new List<string>();
        var active = await _packages.ListAsync(false, ct);
        var schemaName = package.SchemaName;
        if (PackageRules.NameTaken(active, schemaName))
        {
            schemaName = PackageRules.NextCopyName(active, schemaName);
            conflicts.Add($"A package named '{package.SchemaName}' already exists. It will be imported as '{schemaName}'.");
        }

        var preview = new ImportPackagePreview(package.DocumentType, schemaName, package.PackageVersion.Value,
            package.SchemaVersion.Value, package.Schema.Fields.Count, SchemaPackageMapper.RuleCount(package));
        return new ImportValidationResult(true, validation.Errors, validation.Warnings, conflicts, preview);
    }
}

public sealed class ImportPackageCommandHandler : IRequestHandler<ImportPackageCommand, ImportPackageResult>
{
    private readonly ISchemaPackageValidator _validator;
    private readonly ISchemaPackageRepository _packages;
    private readonly IPackageIdGenerator _ids;
    private readonly TimeProvider _clock;

    private readonly Microsoft.Extensions.Logging.ILogger<ImportPackageCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public ImportPackageCommandHandler(ISchemaPackageValidator validator, ISchemaPackageRepository packages, IPackageIdGenerator ids, TimeProvider clock,
        Microsoft.Extensions.Logging.ILogger<ImportPackageCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    { _validator = validator; _packages = packages; _ids = ids; _clock = clock; _logger = logger; _context = context; }

    /// <summary>
    /// Re-validates server-side (the validate step is advisory), then registers the package as Imported under a new id. Like a
    /// newly created custom schema, it is active as soon as it is imported and leaves other packages of the same type unchanged.
    /// </summary>
    public async Task<ImportPackageResult> Handle(ImportPackageCommand request, CancellationToken ct)
    {
        var validation = _validator.Validate(request.Files, isImport: true);
        if (!validation.IsValid)
            return new ImportPackageResult(ImportOutcome.Invalid, null,
                new ImportValidationResult(false, validation.Errors, validation.Warnings, [], null), validation.Errors.Select(e => $"{e.Target}: {e.Message}").ToList());

        SchemaPackage package;
        try
        {
            package = SchemaPackageFileSet.FromValidatedFiles(request.Files, _ids.Next(), _clock.GetUtcNow());
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException)
        {
            return new ImportPackageResult(ImportOutcome.Invalid, null, null, [ex.Message]);
        }

        var semantic = PackageRules.Check(package);
        if (semantic.Count > 0) return new ImportPackageResult(ImportOutcome.Invalid, null, null, semantic);

        // An existing name gets the next free "X Copy" name, so restoring or re-importing a schema never fails on its name.
        // The import is active straight away, the same as a newly created schema: it has passed the activation checks above,
        // and enabling does not require a document type to have only one active package.
        var active = await _packages.ListAsync(false, ct);
        var schemaName = PackageRules.NameTaken(active, package.SchemaName) ? PackageRules.NextCopyName(active, package.SchemaName) : package.SchemaName;
        package = new SchemaPackage(package.Metadata with { Enabled = true }, package.DocumentType, schemaName, new SchemaDefinition(schemaName, package.Schema.DocumentType, package.Schema.Fields, package.Schema.Rules),
            package.Classifier, package.Documentation, package.Mappings,
            // Tests name the schema they expect, so they follow the new name when the import is renamed.
            package.Tests.Select(t => new TestDefinition(t.SampleFile, t.ExpectedClassification, schemaName, t.ExpectedFields, t.ExpectedJson, t.Id, t.Name, t.Description, t.ExpectedConfidence, t.Tags, t.Enabled)).ToList(),
            package.ValidationRules, package.TestAssetFiles, package.ReviewSettings);

        await _packages.AddAsync(package, ct);
        PackageRules.AuditClassifier(_logger, _context, package.PackageId.Value, "Imported", package.UpdatedDate);
        PackageRules.AuditPackage(_logger, _context, package.PackageId.Value, "Imported", $"files={request.Files.Count}", package.UpdatedDate);
        var detail = SchemaPackageMapper.ToDetail(new SchemaPackageRecord(package), request.CanManage);
        return new ImportPackageResult(ImportOutcome.Imported, new ImportPackageResponse(detail, validation.Warnings), null, []);
    }
}
