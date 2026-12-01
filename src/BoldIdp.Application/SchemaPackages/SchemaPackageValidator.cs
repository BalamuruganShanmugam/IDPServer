using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Code = BoldIdp.Domain.SchemaPackages.SchemaPackageValidationErrorCode;
using Cat = BoldIdp.Domain.SchemaPackages.SchemaPackageValidationCategory;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// Pure validator for an in-memory package file set (FR-7L, R23). It never touches disk, archives or the network,
/// never executes package content (regexes are only compiled, with a timeout) and never throws for invalid input.
/// Expected layout: <c>package.json</c>, <c>schema.json</c>, <c>classifier.json</c>, optional <c>validation.json</c>, <c>README.md</c>,
/// optional <c>mappings/*.json</c> and <c>tests/*.json</c>.
/// </summary>
public sealed class SchemaPackageValidator : ISchemaPackageValidator
{
    private const string MetadataFile = "package.json";
    private const string SchemaFile = "schema.json";
    private const string ClassifierFile = "classifier.json";
    private const string ValidationFile = "validation.json";
    private const string TestAssetsFile = "test-assets.json";
    private const string ReadmeFile = "README.md";

    // Platform vocabulary (FR-3.1).
    private static readonly string[] Vocabulary =
        ["Invoice", "Purchase Order", "Bank Statement", "Receipt", "Tax Document", "ID Card", "Passport", "Unknown"];

    // Nested quantifier shapes such as (a+)+ or (.*)* that cause catastrophic backtracking.
    private static readonly Regex NestedQuantifier =
        new(@"\((?:[^()\\]|\\.)*[+*](?:[^()\\]|\\.)*\)\s*(?:[+*]|\{\d+,\d*\})", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    private readonly SchemaPackageValidationOptions _limits;
    private readonly ISchemaPackageSource _systemPackages;

    public SchemaPackageValidator(IOptions<SchemaPackageValidationOptions> options, ISchemaPackageSource systemPackages)
    {
        _limits = options.Value;
        _systemPackages = systemPackages;
    }

    public SchemaPackageValidationResult Validate(IReadOnlyList<SchemaPackageFile>? files, bool isImport = true)
    {
        var findings = new List<SchemaPackageValidationError>();
        try
        {
            Run(files, isImport, findings);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            findings.Add(Error(Code.ValidationFailed, "Validation could not be completed; the package is rejected.", "package", Cat.Structure));
        }
        return new SchemaPackageValidationResult(findings);
    }

    private void Run(IReadOnlyList<SchemaPackageFile>? files, bool isImport, List<SchemaPackageValidationError> f)
    {
        if (files is null || files.Count == 0)
        {
            f.Add(Error(Code.NoFiles, "The package contains no files.", "package", Cat.Structure));
            return;
        }

        var byPath = CheckStructure(files, f);

        foreach (var required in new[] { SchemaFile, ClassifierFile, ReadmeFile, MetadataFile })
            if (!byPath.ContainsKey(required))
                f.Add(Error(Code.MissingRequiredFile, $"Required file is missing: {required}.", required, Cat.Structure));

        var json = new Dictionary<string, JsonDocument>(StringComparer.Ordinal);
        try
        {
            foreach (var (path, file) in byPath.Where(p => p.Key.EndsWith(".json", StringComparison.Ordinal)))
                if (TryParseJson(path, file.Content, f) is { } doc) json[path] = doc;

            var meta = json.TryGetValue(MetadataFile, out var m) ? ReadMetadata(m.RootElement, isImport, f) : null;
            var schema = Read<SchemaDefinition>(json, SchemaFile, Code.InvalidSchema, Cat.Schema, f);
            var classifier = Read<ClassifierDefinition>(json, ClassifierFile, Code.InvalidClassifier, Cat.Classifier, f);

            if (schema is not null) CheckSchema(schema, f);
            if (classifier is not null) CheckClassifier(classifier, f);

            var mappings = byPath.Keys.Where(p => p.StartsWith("mappings/", StringComparison.Ordinal) && json.ContainsKey(p)).Order(StringComparer.Ordinal)
                .Select(p => (p, Read<MappingDefinition>(json, p, Code.InvalidMapping, Cat.Mapping, f))).ToList();
            var tests = byPath.Keys.Where(p => p.StartsWith("tests/", StringComparison.Ordinal) && json.ContainsKey(p)).Order(StringComparer.Ordinal)
                .Select(p => (p, Read<TestDefinition>(json, p, Code.InvalidTest, Cat.Test, f))).ToList();
            var validationRules = ReadValidation(json, f);
            var testAssetFiles = Read<IReadOnlyList<TestAssetFileDefinition>>(json, TestAssetsFile, Code.InvalidTest, Cat.Test, f);

            if (schema is not null && classifier is not null)
                foreach (var error in ClassifierDefinitionChecks.CheckSchemaReferences(classifier, schema))
                    f.Add(Error(Code.InvalidClassifier, error, ClassifierFile, Cat.Classifier));

            if (schema is not null)
            {
                foreach (var (path, mapping) in mappings.Where(x => x.Item2 is not null))
                {
                    foreach (var error in MappingDefinitionChecks.Check(mapping!))
                        f.Add(Error(Code.InvalidMapping, error, path, Cat.Mapping));
                    foreach (var error in MappingDefinitionChecks.CheckSchemaReferences(mapping!, schema))
                        f.Add(Error(Code.UnknownMappingSchemaField, error, path, Cat.Mapping));
                }
                if (validationRules is not null)
                {
                    foreach (var rule in validationRules)
                    {
                        foreach (var error in ValidationRuleDefinitionChecks.Check(rule, schema.Fields))
                        {
                            var code = error.Contains("unknown field", StringComparison.OrdinalIgnoreCase)
                                || error.Contains("dependent field", StringComparison.OrdinalIgnoreCase)
                                ? Code.UnknownValidationRuleField
                                : Code.InvalidValidationRule;
                            f.Add(Error(code, error, ValidationFile, Cat.ValidationRule));
                        }
                    }
                }

                foreach (var (path, test) in tests.Where(x => x.Item2 is not null))
                    CheckTest(test!, path, schema, meta, f);
            }

            if (testAssetFiles is not null)
            {
                foreach (var file in testAssetFiles)
                {
                    if (file.ContentBase64.Length == 0)
                        f.Add(Error(Code.InvalidTest, $"Test asset file '{file.FileName}' has empty content.", TestAssetsFile, Cat.Test));
                }
            }

            CheckDocumentTypes(meta, schema, tests, f);

            if (byPath.TryGetValue(ReadmeFile, out var readme))
            {
                if (string.IsNullOrWhiteSpace(readme.Content))
                {
                    f.Add(new SchemaPackageValidationError(Code.InvalidDocumentation, "README.md is empty.", ReadmeFile, Cat.Documentation, SchemaPackageValidationSeverity.Warning));
                }
                else
                {
                    try
                    {
                        var documentation = SchemaDocumentation.FromMarkdown(readme.Content);
                        foreach (var error in documentation.CheckValidationErrors())
                            f.Add(new SchemaPackageValidationError(Code.InvalidDocumentation, error, ReadmeFile, Cat.Documentation));
                    }
                    catch (ArgumentException ex)
                    {
                        f.Add(new SchemaPackageValidationError(Code.InvalidDocumentation, ex.Message, ReadmeFile, Cat.Documentation));
                    }
                }
            }
        }
        finally
        {
            foreach (var d in json.Values) d.Dispose();
        }
    }

    private Dictionary<string, SchemaPackageFile> CheckStructure(IReadOnlyList<SchemaPackageFile> files, List<SchemaPackageValidationError> f)
    {
        var byPath = new Dictionary<string, SchemaPackageFile>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;

        if (files.Count > _limits.MaxFileCount)
            f.Add(Error(Code.TooManyFiles, $"The package has {files.Count} files; the limit is {_limits.MaxFileCount}.", "package", Cat.Limits));

        foreach (var file in files)
        {
            if (file is null || file.Path is null)
            {
                f.Add(Error(Code.InvalidPath, "A file entry has no path.", "package", Cat.Structure));
                continue;
            }

            var path = file.Path.Replace('\\', '/');
            var segments = path.Split('/');
            if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || segments.Any(s => s.Length == 0 && path != "") && !path.StartsWith('/'))
            {
                f.Add(Error(Code.InvalidPath, "The file path is empty or malformed.", Safe(file.Path), Cat.Structure));
                continue;
            }
            if (segments.Any(s => s == ".."))
            {
                f.Add(Error(Code.PathTraversal, "Path traversal segments are not allowed.", Safe(file.Path), Cat.Security));
                continue;
            }
            if (path.StartsWith('/') || (path.Length > 1 && path[1] == ':'))
            {
                f.Add(Error(Code.AbsolutePath, "Absolute paths are not allowed.", Safe(file.Path), Cat.Security));
                continue;
            }
            if (!seen.Add(path))
            {
                f.Add(Error(Code.DuplicateEntry, "Duplicate package entry.", Safe(path), Cat.Security));
                continue;
            }

            var known = path is MetadataFile or SchemaFile or ClassifierFile or ValidationFile or TestAssetsFile or ReadmeFile
                || (segments.Length == 2 && segments[0] is "mappings" or "tests" && segments[1].EndsWith(".json", StringComparison.Ordinal) && segments[1].Length > 5);
            if (!known)
            {
                f.Add(Error(Code.UnexpectedEntry, "Unexpected package entry.", Safe(path), Cat.Structure));
                continue;
            }

            var content = file.Content ?? string.Empty;
            var size = Encoding.UTF8.GetByteCount(content);
            total += size;
            if (size > _limits.MaxFileSizeBytes)
                f.Add(Error(Code.FileTooLarge, $"The file exceeds {_limits.MaxFileSizeBytes} bytes.", path, Cat.Limits));
            else if (path.EndsWith(".json", StringComparison.Ordinal) && size > _limits.MaxJsonSizeBytes)
                f.Add(Error(Code.JsonTooLarge, $"The JSON document exceeds {_limits.MaxJsonSizeBytes} bytes.", path, Cat.Limits));
            byPath[path] = new SchemaPackageFile(path, content);
        }

        if (total > _limits.MaxPackageSizeBytes)
            f.Add(Error(Code.PackageTooLarge, $"The package exceeds {_limits.MaxPackageSizeBytes} bytes.", "package", Cat.Limits));
        return byPath;
    }

    private JsonDocument? TryParseJson(string path, string content, List<SchemaPackageValidationError> f)
    {
        if (Encoding.UTF8.GetByteCount(content) > Math.Min(_limits.MaxFileSizeBytes, _limits.MaxJsonSizeBytes))
            return null; // already reported as a limit error; never parse oversized input
        if (Depth(content) > _limits.MaxJsonDepth)
        {
            f.Add(Error(Code.JsonTooDeep, $"JSON nesting exceeds {_limits.MaxJsonDepth} levels.", path, Cat.Limits));
            return null;
        }
        try
        {
            return JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = _limits.MaxJsonDepth + 1 });
        }
        catch (JsonException)
        {
            f.Add(Error(Code.MalformedJson, "The JSON is malformed.", path, Cat.Json));
            return null;
        }
    }

    /// <summary>Counts bracket nesting outside strings without parsing, so deep input is rejected cheaply.</summary>
    private static int Depth(string s)
    {
        int depth = 0, max = 0;
        var inString = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c is '{' or '[') max = Math.Max(max, ++depth);
            else if (c is '}' or ']') depth--;
        }
        return max;
    }

    // validation.json is either the earlier plain array of rules or { "rules": [], "reviewSettings": {} }.
    private static IReadOnlyList<ValidationRuleDefinition>? ReadValidation(Dictionary<string, JsonDocument> json, List<SchemaPackageValidationError> f)
    {
        if (!json.TryGetValue(ValidationFile, out var doc)) return null;
        try { return ValidationArtifactDefinition.Parse(doc.RootElement, JsonSerializerOptions.Web).Rules; }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            f.Add(Error(Code.InvalidValidationRule, $"The definition is invalid: {ex.GetType().Name}.", ValidationFile, Cat.ValidationRule));
            return null;
        }
    }

    private static T? Read<T>(Dictionary<string, JsonDocument> json, string path, Code code, Cat cat, List<SchemaPackageValidationError> f) where T : class
    {
        if (!json.TryGetValue(path, out var doc)) return null;
        try
        {
            // schema.json: a blank "dataType" is missing and inferred (S-005R); other content is untouched.
            if (typeof(T) == typeof(SchemaDefinition))
                return JsonSerializer.Deserialize<T>(SchemaFieldMetadata.FillMissingDataTypes(doc.RootElement.GetRawText()), JsonSerializerOptions.Web);
            return doc.RootElement.Deserialize<T>(JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            f.Add(Error(code, $"The definition is invalid: {ex.GetType().Name}.", path, cat));
            return null;
        }
    }

    private sealed record Meta(string? DocumentType, string? SchemaName, string? PackageId);

    private Meta? ReadMetadata(JsonElement root, bool isImport, List<SchemaPackageValidationError> f)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            f.Add(Error(Code.InvalidMetadata, "Package metadata must be a JSON object.", MetadataFile, Cat.Json));
            return null;
        }

        string? Str(string name) =>
            root.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } p
                ? p.Value.GetString() : null;

        foreach (var name in new[] { "packageId", "packageVersion", "schemaVersion", "source", "documentType", "schemaName" })
            if (string.IsNullOrWhiteSpace(Str(name)))
                f.Add(Error(Code.MetadataMissing, $"Metadata field is missing: {name}.", MetadataFile, Cat.Structure));

        if (Str("packageVersion") is { } pv)
            try { _ = new PackageVersion(pv); } catch (ArgumentException) { f.Add(Error(Code.InvalidPackageVersion, "PackageVersion must be semver major.minor.patch.", MetadataFile, Cat.Version)); }
        if (Str("schemaVersion") is { } sv)
            try { _ = new SchemaVersion(sv); } catch (ArgumentException) { f.Add(Error(Code.InvalidSchemaVersion, "SchemaVersion must be major.minor.", MetadataFile, Cat.Version)); }

        foreach (var name in new[] { "createdDate", "updatedDate" })
            if (Str(name) is { } d && !DateTimeOffset.TryParse(d, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                f.Add(Error(Code.InvalidMetadata, $"Metadata date is invalid: {name}.", MetadataFile, Cat.Structure));

        if (Str("source") is { } src)
        {
            if (!Enum.TryParse<SchemaSource>(src, true, out var source) || !Enum.IsDefined(source) || int.TryParse(src, out _))
                f.Add(Error(Code.InvalidMetadata, "Source must be System, Imported or TenantDefined.", MetadataFile, Cat.Source));
            else if (isImport && source == SchemaSource.System)
                f.Add(Error(Code.ImportedSourceSystem, "An imported package cannot have the System source.", MetadataFile, Cat.Source));
        }

        var id = Str("packageId");
        var schemaName = Str("schemaName");
        if (isImport)
        {
            var clash = id is not null && _systemPackages.GetAll().Any(p =>
                string.Equals(p.PackageId.Value, id, StringComparison.OrdinalIgnoreCase));
            if (clash)
                f.Add(Error(Code.SystemPackageOverwrite, "An imported package cannot overwrite a system package.", MetadataFile, Cat.Source));
        }

        return new Meta(Str("documentType"), schemaName, id);
    }

    private void CheckSchema(SchemaDefinition schema, List<SchemaPackageValidationError> f)
    {
        if (schema.Fields.Count == 0)
            f.Add(Error(Code.SchemaNoFields, "The schema has no fields.", SchemaFile, Cat.Schema));
        foreach (var g in schema.Fields.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            f.Add(Error(Code.DuplicateFieldName, $"Duplicate field name: {g.Key}.", SchemaFile, Cat.Schema));
        foreach (var g in schema.Fields.GroupBy(x => x.DisplayOrder).Where(g => g.Count() > 1))
            f.Add(Error(Code.DuplicateDisplayOrder, $"Duplicate display order: {g.Key}.", SchemaFile, Cat.Schema));
        foreach (var field in schema.Fields.Where(x => x.Pattern is not null))
            CheckRegex(field.Pattern!, $"{SchemaFile}#{field.Name}", Code.InvalidFieldPattern, Cat.Schema, f);
        foreach (var error in SchemaRuleChecks.Check(schema))
            f.Add(Error(Code.InvalidSchema, error, SchemaFile, Cat.Schema));
    }

    private void CheckClassifier(ClassifierDefinition classifier, List<SchemaPackageValidationError> f)
    {
        foreach (var pattern in classifier.RegexPatterns)
            CheckRegex(pattern, ClassifierFile, Code.InvalidRegex, Cat.Classifier, f);
    }

    /// <summary>Compiles (never matches) a pattern with a timeout and rejects oversized or backtracking-prone shapes.</summary>
    private void CheckRegex(string pattern, string target, Code invalidCode, Cat cat, List<SchemaPackageValidationError> f)
    {
        if (pattern.Length > _limits.MaxRegexLength)
        {
            f.Add(Error(Code.UnsafeRegex, $"A regex exceeds {_limits.MaxRegexLength} characters.", target, cat));
            return;
        }
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(_limits.RegexTimeoutMilliseconds));
        }
        catch (ArgumentException)
        {
            f.Add(Error(invalidCode, "A regex does not compile.", target, cat));
            return;
        }
        bool nested;
        try { nested = NestedQuantifier.IsMatch(pattern); }
        catch (RegexMatchTimeoutException) { nested = true; }
        if (nested)
            f.Add(Error(Code.UnsafeRegex, "A regex has nested quantifiers that risk catastrophic backtracking.", target, cat));
    }

    private static void CheckTest(TestDefinition test, string path, SchemaDefinition schema, Meta? meta, List<SchemaPackageValidationError> f)
    {
        if (meta?.DocumentType is { } dt && !string.Equals(test.ExpectedClassification, dt, StringComparison.OrdinalIgnoreCase))
            f.Add(Error(Code.TestClassificationMismatch, "Expected classification does not match the package document type.", path, Cat.Test));
        if (meta?.SchemaName is { } sn && !string.Equals(test.ExpectedSchema, sn, StringComparison.OrdinalIgnoreCase))
            f.Add(Error(Code.TestSchemaMismatch, "Expected schema does not match the package schema name.", path, Cat.Test));
        var names = schema.Fields.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var field in test.ExpectedFields.Where(x => !names.Contains(x)))
            f.Add(Error(Code.UnknownTestField, $"Expected field is not in the schema: {field}.", path, Cat.Test));
    }

    private static void CheckDocumentTypes(Meta? meta, SchemaDefinition? schema, List<(string, TestDefinition?)> tests, List<SchemaPackageValidationError> f)
    {
        void InVocabulary(string? type, string target)
        {
            if (type is not null && !Vocabulary.Contains(type, StringComparer.OrdinalIgnoreCase))
                f.Add(Error(Code.UnknownDocumentType, "The document type is not in the platform vocabulary.", target, Cat.DocumentType));
        }

        InVocabulary(meta?.DocumentType, MetadataFile);
        InVocabulary(schema?.DocumentType, SchemaFile);
        foreach (var (path, t) in tests.Where(x => x.Item2 is not null))
            InVocabulary(t!.ExpectedClassification, path);

        if (meta?.DocumentType is { } a && schema?.DocumentType is { } b && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            f.Add(Error(Code.DocumentTypeMismatch, "The document type differs between package.json and schema.json.", SchemaFile, Cat.DocumentType));
        if (meta?.SchemaName is { } n && schema?.SchemaName is { } m && !string.Equals(n, m, StringComparison.OrdinalIgnoreCase))
            f.Add(Error(Code.DocumentTypeMismatch, "The schema name differs between package.json and schema.json.", SchemaFile, Cat.DocumentType));
    }

    private static string Safe(string value) =>
        new(value.Where(c => !char.IsControl(c)).Take(120).ToArray());

    private static SchemaPackageValidationError Error(Code code, string message, string target, Cat category) =>
        new(code, message, target, category);
}
