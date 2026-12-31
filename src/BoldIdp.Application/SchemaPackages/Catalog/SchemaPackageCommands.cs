using BoldIdp.Domain.SchemaPackages;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.SchemaPackages.Catalog;

public enum SchemaPackageOutcome
{
    Success = 0,
    NotFound,
    /// <summary>The operation is not allowed for this package (system packages are immutable).</summary>
    Immutable,
    /// <summary>The package is archived; only view, export and restore are allowed.</summary>
    Archived,
    /// <summary>The content or lifecycle change failed server validation.</summary>
    Invalid,
    /// <summary>The change collides with another package or lifecycle state.</summary>
    Conflict,
    /// <summary>The caller did not state which package version it edited.</summary>
    PreconditionRequired,
    /// <summary>The package changed since the caller read it.</summary>
    VersionMismatch,
    /// <summary>The change removes, renames or retypes fields that processed documents may use, and was not confirmed.</summary>
    BreakingChange
}

/// <summary>Result of a package mutation. <see cref="Errors"/> carries the failure reasons for the client.</summary>
public sealed record SchemaPackageResult(SchemaPackageOutcome Outcome, SchemaPackageDetailDto? Package, IReadOnlyList<string> Errors)
{
    /// <summary>On a successful save that changed fields: what changed, the schema it belongs to and the schema versions before and after.</summary>
    public IReadOnlyList<BoldIdp.Application.SchemaPackages.SchemaFieldChange> FieldChanges { get; init; } = [];
    public string? SchemaName { get; init; }
    public string? FromSchemaVersion { get; init; }
    public string? ToSchemaVersion { get; init; }

    /// <summary>The schema as saved.</summary>
    public SchemaDefinition? Schema { get; init; }

    public static SchemaPackageResult Ok(SchemaPackageDetailDto package) => new(SchemaPackageOutcome.Success, package, []);
    public static SchemaPackageResult Fail(SchemaPackageOutcome outcome, params string[] errors) => new(outcome, null, errors);
}

/// <summary>Package-wide editable content. Identity, source, versions and dates are server-owned.</summary>
public sealed record SavePackageRequest(
    SchemaDefinition Schema,
    ClassifierDefinition Classifier,
    SchemaDocumentation Documentation,
    IReadOnlyList<MappingDefinition>? Mappings,
    IReadOnlyList<TestDefinition>? Tests,
    IReadOnlyList<ValidationRuleDefinition>? ValidationRules = null,
    ReviewSettingsDefinition? ReviewSettings = null);

/// <summary>README.md content. Sections follow <see cref="SchemaDocumentation"/>.</summary>
public sealed record SaveReadmeRequest(string Markdown);

public sealed record DocumentationSectionDto(string Section, string Content, DateTimeOffset? LastModified, string? LastModifiedBy);

public sealed record UpdateDocumentationSectionRequest(string Content, string? LastModifiedBy);

public sealed record DocumentationPreviewRequest(IReadOnlyDictionary<string, string>? Sections);

public sealed record DocumentationPreviewResponse(string Html);

public sealed record DuplicatePackageRequest(string? SchemaName, string? Description = null);

public sealed record DuplicatePackageAdvancedRequest(
    string NewPackageName,
    string? NewPackageDescription,
    string? NewPackageCategory,
    IReadOnlyList<string>? NewPackageTags,
    bool CopySchema = true,
    bool CopyClassifier = true,
    bool CopyMapping = true,
    bool CopyValidation = true,
    bool CopyDocumentation = true,
    bool CopyTests = true,
    bool CopyTestAssetFiles = true,
    bool ResetVersion = true,
    bool ResetMetadata = false);

public sealed record ArtifactCopyOptionsDto(
    bool CopySchema,
    bool CopyClassifier,
    bool CopyMapping,
    bool CopyValidation,
    bool CopyDocumentation,
    bool CopyTests,
    bool CopyTestAssetFiles);

public sealed record DuplicationTemplateDto(
    string SourcePackageId,
    string SourcePackageName,
    string DefaultNewName,
    bool MetadataInheritance,
    ArtifactCopyOptionsDto ArtifactCopyOptions);

public sealed record ArchivePackageRequest(string? Reason);

public sealed record AddMappingEntryRequest(MappingDestination Destination, MappingEntryDefinition Entry);

public sealed record UpdateMappingEntryRequest(
    MappingDestination Destination,
    string? SchemaField,
    string? TargetField,
    MappingTransform? Transform,
    bool? Placeholder,
    string? Description,
    string? Condition,
    string? DefaultValue,
    bool? Required);

public sealed record AddMappingDestinationRequest(MappingDestination Destination, IReadOnlyList<MappingEntryDefinition>? Entries);

public sealed record AddValidationRuleRequest(ValidationRuleDefinition Rule);

public sealed record UpdateValidationRuleRequest(
    string? Name,
    string? Description,
    string? FieldName,
    ValidationRuleType? RuleType,
    IReadOnlyDictionary<string, System.Text.Json.JsonElement>? Parameters,
    string? ErrorMessage,
    bool? Enabled,
    ValidationSeverity? Severity,
    int? MinimumConfidence = null);

public sealed record CreateBlankPackageRequest(
    string PackageName,
    string? Description,
    string DocumentCategory,
    IReadOnlyList<string>? Tags);

public sealed record AddSchemaFieldRequest(FieldDefinition Field);

public sealed record UpdateSchemaFieldRequest(
    string? Name,
    FieldDataType? DataType,
    bool? Required,
    IReadOnlyList<string>? Hints,
    int? DisplayOrder,
    string? DisplayName = null,
    IReadOnlyList<FieldDefinition>? Children = null);

public sealed record AddKeywordRequest(KeywordDefinition Keyword);
public sealed record UpdateKeywordRequest(string? Term, double? Weight);
public sealed record AddPatternRequest(string Pattern);
public sealed record AddConfidenceRuleRequest(ConfidenceRuleDefinition Rule);
public sealed record UpdateConfidenceRuleRequest(string? Name, double? Weight);
public sealed record UpdateLlmEscalationRequest(bool Enabled, double Threshold, string? Provider);

public sealed record AddTestCaseRequest(
    string SampleFile,
    string? Id,
    string? Name,
    string? Description,
    IReadOnlyList<string>? ExpectedFields,
    string ExpectedClassification,
    double? ExpectedConfidence,
    IReadOnlyList<string>? Tags,
    bool Enabled,
    string? ExpectedJson);

public sealed record UpdateTestCaseRequest(
    string? SampleFile,
    string? Name,
    string? Description,
    IReadOnlyList<string>? ExpectedFields,
    string? ExpectedClassification,
    double? ExpectedConfidence,
    IReadOnlyList<string>? Tags,
    bool? Enabled,
    string? ExpectedJson);

public sealed record UploadTestAssetRequest(string FileName, string ContentBase64);

public sealed record RunTestCasesRequest(IReadOnlyList<string>? TestCaseIds, bool Parallel = false);

public sealed record TestExecutionResultDto(
    string TestCaseId,
    string TestCaseName,
    bool Passed,
    string ActualClassification,
    double? ActualConfidence,
    IReadOnlyList<string> ActualFields,
    IReadOnlyList<string> ExpectedFields,
    IReadOnlyList<string> Errors,
    TimeSpan Duration);

public sealed record RunTestCasesResponse(DateTimeOffset ExecutedAt, IReadOnlyList<TestExecutionResultDto> Results);

/// <summary>One independently saved package artifact. Applying it replaces only that artifact; the rest of the package is untouched.</summary>
public abstract record PackageArtifactChange
{
    internal abstract SchemaPackage Apply(SchemaPackage package, PackageMetadata metadata);
}

/// <summary>schema.json</summary>
public sealed record SchemaArtifactChange(SchemaDefinition Schema) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Schema);
        var existingByName = p.Classifier.ClassificationFields
            .ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
        var syncedFields = Schema.Fields
            .Select(f => existingByName.TryGetValue(f.Name, out var existing)
                ? existing
                : new ClassificationFieldDefinition(f.Name, true, ClassificationWeight.Medium))
            .ToArray();
        if (syncedFields.Length > 0 && !syncedFields.Any(f => f.Enabled))
            syncedFields[0] = new ClassificationFieldDefinition(syncedFields[0].FieldName, true, syncedFields[0].Weight);
        var classifier = new ClassifierDefinition(
            p.Classifier.Keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases,
            p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation,
            autoAssignSchema: p.Classifier.AutoAssignSchema, classificationFields: syncedFields);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

/// <summary>schema.json "rules" only; fields are untouched.</summary>
public sealed record SchemaRulesArtifactChange(IReadOnlyList<SchemaRuleDefinition> Rules) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Rules);
        if (Rules.Any(r => r is null)) throw new ArgumentException("Rules must not contain null.", nameof(Rules));
        var schema = new SchemaDefinition(p.Schema.SchemaName, p.Schema.DocumentType, p.Schema.Fields, Rules);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

/// <summary>classifier.json</summary>
public sealed record ClassifierArtifactChange(ClassifierDefinition Classifier) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

/// <summary>mappings/*.json (the mapping artifact)</summary>
public sealed record MappingArtifactChange(IReadOnlyList<MappingDefinition> Mappings) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Mappings);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddMappingEntryArtifactChange(AddMappingEntryRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var mappings = p.Mappings.ToList();
        var index = mappings.FindIndex(x => x.Destination == Request.Destination);
        if (index < 0)
        {
            mappings.Add(new MappingDefinition(Request.Destination, [Request.Entry]));
        }
        else
        {
            var entries = mappings[index].Entries.Concat([Request.Entry]).ToArray();
            mappings[index] = new MappingDefinition(mappings[index].Destination, entries, mappings[index].ApiConfiguration);
        }

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveMappingEntryArtifactChange(MappingDestination Destination, int EntryIndex) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        var mappings = p.Mappings.ToList();
        var mapIndex = mappings.FindIndex(x => x.Destination == Destination);
        if (mapIndex < 0)
            throw new ArgumentException($"Mapping destination '{Destination}' was not found.");

        var entries = mappings[mapIndex].Entries.ToList();
        if (EntryIndex < 0 || EntryIndex >= entries.Count)
            throw new ArgumentException($"Entry index '{EntryIndex}' is out of range for destination '{Destination}'.");

        entries.RemoveAt(EntryIndex);
        if (entries.Count == 0) mappings.RemoveAt(mapIndex);
        else mappings[mapIndex] = new MappingDefinition(mappings[mapIndex].Destination, entries, mappings[mapIndex].ApiConfiguration);

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateMappingEntryArtifactChange(MappingDestination Destination, int EntryIndex, UpdateMappingEntryRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var mappings = p.Mappings.ToList();
        var mapIndex = mappings.FindIndex(x => x.Destination == Destination);
        if (mapIndex < 0)
            throw new ArgumentException($"Mapping destination '{Destination}' was not found.");

        var entries = mappings[mapIndex].Entries.ToList();
        if (EntryIndex < 0 || EntryIndex >= entries.Count)
            throw new ArgumentException($"Entry index '{EntryIndex}' is out of range for destination '{Destination}'.");

        var existing = entries[EntryIndex];
        entries[EntryIndex] = new MappingEntryDefinition(
            Request.SchemaField ?? existing.SchemaField,
            Request.TargetField ?? existing.TargetField,
            Request.Transform ?? existing.Transform,
            Request.Placeholder ?? existing.Placeholder,
            Request.Description ?? existing.Description,
            Request.Condition ?? existing.Condition,
            Request.DefaultValue ?? existing.DefaultValue,
            Request.Required ?? existing.Required);

        mappings[mapIndex] = new MappingDefinition(mappings[mapIndex].Destination, entries, mappings[mapIndex].ApiConfiguration);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddMappingDestinationArtifactChange(AddMappingDestinationRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var entries = Request.Entries?.ToArray() ?? [];
        if (entries.Length == 0)
            throw new ArgumentException("A destination mapping must contain at least one entry.", nameof(Request));

        var mappings = p.Mappings.ToList();
        if (mappings.Any(x => x.Destination == Request.Destination))
            throw new ArgumentException($"Destination '{Request.Destination}' already exists.", nameof(Request));

        mappings.Add(new MappingDefinition(Request.Destination, entries));
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddSchemaFieldArtifactChange(AddSchemaFieldRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var fields = p.Schema.Fields.ToList();
        if (fields.Any(x => string.Equals(x.Name, Request.Field.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Schema field '{Request.Field.Name}' already exists.", nameof(Request));

        fields.Add(Request.Field);
        var schema = new SchemaDefinition(p.Schema.SchemaName, p.Schema.DocumentType, fields, p.Schema.Rules);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveSchemaFieldArtifactChange(string FieldId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(FieldId)) throw new ArgumentException("Field id is required.", nameof(FieldId));
        var fields = p.Schema.Fields.ToList();
        var index = fields.FindIndex(x => string.Equals(x.Name, FieldId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Schema field '{FieldId}' was not found.", nameof(FieldId));
        fields.RemoveAt(index);

        var schema = new SchemaDefinition(p.Schema.SchemaName, p.Schema.DocumentType, fields, p.Schema.Rules);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateSchemaFieldArtifactChange(string FieldId, UpdateSchemaFieldRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(FieldId)) throw new ArgumentException("Field id is required.", nameof(FieldId));
        ArgumentNullException.ThrowIfNull(Request);

        var fields = p.Schema.Fields.ToList();
        var index = fields.FindIndex(x => string.Equals(x.Name, FieldId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Schema field '{FieldId}' was not found.", nameof(FieldId));

        var existing = fields[index];
        var replacement = new FieldDefinition(
            Request.Name ?? existing.Name,
            Request.DataType ?? existing.DataType,
            Request.Required ?? existing.Required,
            Request.Hints ?? existing.Hints,
            Request.DisplayOrder ?? existing.DisplayOrder,
            // A renamed field keeps a custom label; a label that was just the generated one follows the new name.
            Request.DisplayName ?? (existing.DisplayName == SchemaFieldMetadata.DisplayNameFrom(existing.Name) ? null : existing.DisplayName),
            Request.Children ?? existing.Children,
            existing.ConfidenceThreshold,
            existing.Id);

        if (!string.Equals(existing.Name, replacement.Name, StringComparison.OrdinalIgnoreCase)
            && fields.Where((_, i) => i != index).Any(x => string.Equals(x.Name, replacement.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Schema field '{replacement.Name}' already exists.", nameof(Request));

        fields[index] = replacement;
        var schema = new SchemaDefinition(p.Schema.SchemaName, p.Schema.DocumentType, fields, p.Schema.Rules);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddClassifierKeywordArtifactChange(AddKeywordRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var keywords = p.Classifier.Keywords.ToList();
        keywords.Add(Request.Keyword);
        var classifier = new ClassifierDefinition(keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateClassifierKeywordArtifactChange(string KeywordId, UpdateKeywordRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(KeywordId)) throw new ArgumentException("Keyword id is required.", nameof(KeywordId));
        ArgumentNullException.ThrowIfNull(Request);

        var keywords = p.Classifier.Keywords.ToList();
        var index = keywords.FindIndex(x => string.Equals(x.Term, KeywordId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Keyword '{KeywordId}' was not found.", nameof(KeywordId));

        var existing = keywords[index];
        keywords[index] = new KeywordDefinition(Request.Term ?? existing.Term, Request.Weight ?? existing.Weight);
        var classifier = new ClassifierDefinition(keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveClassifierKeywordArtifactChange(string KeywordId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(KeywordId)) throw new ArgumentException("Keyword id is required.", nameof(KeywordId));

        var keywords = p.Classifier.Keywords.ToList();
        var index = keywords.FindIndex(x => string.Equals(x.Term, KeywordId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Keyword '{KeywordId}' was not found.", nameof(KeywordId));

        keywords.RemoveAt(index);
        var classifier = new ClassifierDefinition(keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddClassifierPatternArtifactChange(AddPatternRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        if (string.IsNullOrWhiteSpace(Request.Pattern)) throw new ArgumentException("Pattern is required.", nameof(Request));

        var patterns = p.Classifier.RegexPatterns.Concat([Request.Pattern]).ToArray();
        var classifier = new ClassifierDefinition(p.Classifier.Keywords, patterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveClassifierPatternArtifactChange(string PatternId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (!int.TryParse(PatternId, out var index) || index < 0)
            throw new ArgumentException("Pattern id must be a non-negative integer index.", nameof(PatternId));

        var patterns = p.Classifier.RegexPatterns.ToList();
        if (index >= patterns.Count) throw new ArgumentException($"Pattern index '{index}' is out of range.", nameof(PatternId));
        patterns.RemoveAt(index);

        var classifier = new ClassifierDefinition(p.Classifier.Keywords, patterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, p.Classifier.ConfidenceRules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddClassifierRuleArtifactChange(AddConfidenceRuleRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var rules = p.Classifier.ConfidenceRules.ToList();
        rules.Add(Request.Rule);
        var classifier = new ClassifierDefinition(p.Classifier.Keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, rules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateClassifierRuleArtifactChange(string RuleId, UpdateConfidenceRuleRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(RuleId)) throw new ArgumentException("Rule id is required.", nameof(RuleId));
        ArgumentNullException.ThrowIfNull(Request);

        var rules = p.Classifier.ConfidenceRules.ToList();
        var index = rules.FindIndex(x => string.Equals(x.Name, RuleId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Confidence rule '{RuleId}' was not found.", nameof(RuleId));

        var existing = rules[index];
        rules[index] = new ConfidenceRuleDefinition(Request.Name ?? existing.Name, Request.Weight ?? existing.Weight);
        var classifier = new ClassifierDefinition(p.Classifier.Keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, rules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveClassifierRuleArtifactChange(string RuleId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(RuleId)) throw new ArgumentException("Rule id is required.", nameof(RuleId));

        var rules = p.Classifier.ConfidenceRules.ToList();
        var index = rules.FindIndex(x => string.Equals(x.Name, RuleId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Confidence rule '{RuleId}' was not found.", nameof(RuleId));

        rules.RemoveAt(index);
        var classifier = new ClassifierDefinition(p.Classifier.Keywords, p.Classifier.RegexPatterns, p.Classifier.ExamplePhrases, p.Classifier.Threshold, rules, p.Classifier.LlmEscalation).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateClassifierLlmArtifactChange(UpdateLlmEscalationRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var classifier = new ClassifierDefinition(
            p.Classifier.Keywords,
            p.Classifier.RegexPatterns,
            p.Classifier.ExamplePhrases,
            p.Classifier.Threshold,
            p.Classifier.ConfidenceRules,
            new LlmEscalationDefinition(Request.Enabled, Request.Threshold, Request.Provider)).CarrySettings(p.Classifier);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record ValidationArtifactChange(IReadOnlyList<ValidationRuleDefinition> ValidationRules) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(ValidationRules);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddValidationRuleArtifactChange(AddValidationRuleRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var rules = p.ValidationRules.ToList();
        if (rules.Any(x => string.Equals(x.Id, Request.Rule.Id, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Validation rule id '{Request.Rule.Id}' already exists.", nameof(Request));

        rules.Add(Request.Rule);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, rules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveValidationRuleArtifactChange(string RuleId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(RuleId))
            throw new ArgumentException("Rule id is required.", nameof(RuleId));

        var rules = p.ValidationRules.ToList();
        var index = rules.FindIndex(x => string.Equals(x.Id, RuleId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            throw new ArgumentException($"Validation rule '{RuleId}' was not found.", nameof(RuleId));

        rules.RemoveAt(index);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, rules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateValidationRuleArtifactChange(string RuleId, UpdateValidationRuleRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(RuleId))
            throw new ArgumentException("Rule id is required.", nameof(RuleId));
        ArgumentNullException.ThrowIfNull(Request);

        var rules = p.ValidationRules.ToList();
        var index = rules.FindIndex(x => string.Equals(x.Id, RuleId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            throw new ArgumentException($"Validation rule '{RuleId}' was not found.", nameof(RuleId));

        var existing = rules[index];
        rules[index] = new ValidationRuleDefinition(
            existing.Id,
            Request.Name ?? existing.Name,
            Request.Description ?? existing.Description,
            Request.FieldName ?? existing.FieldName,
            Request.RuleType ?? existing.RuleType,
            Request.Parameters ?? existing.Parameters,
            Request.ErrorMessage ?? existing.ErrorMessage,
            Request.Enabled ?? existing.Enabled,
            Request.Severity ?? existing.Severity,
            Request.MinimumConfidence ?? existing.MinimumConfidence);

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, rules, p.TestAssetFiles, p.ReviewSettings);
    }
}

/// <summary>tests/*.json (the test-assets artifact)</summary>
public sealed record TestAssetsArtifactChange(IReadOnlyList<TestDefinition> Tests) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Tests);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record AddTestCaseArtifactChange(AddTestCaseRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var tests = p.Tests.ToList();
        var candidate = new TestDefinition(
            Request.SampleFile,
            Request.ExpectedClassification,
            p.SchemaName,
            Request.ExpectedFields,
            Request.ExpectedJson,
            Request.Id,
            Request.Name,
            Request.Description,
            Request.ExpectedConfidence,
            Request.Tags,
            Request.Enabled);

        if (tests.Any(x => string.Equals(x.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Test case '{candidate.Id}' already exists.", nameof(Request));

        tests.Add(candidate);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateTestCaseArtifactChange(string CaseId, UpdateTestCaseRequest Request) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(CaseId)) throw new ArgumentException("Test case id is required.", nameof(CaseId));
        ArgumentNullException.ThrowIfNull(Request);

        var tests = p.Tests.ToList();
        var index = tests.FindIndex(x => string.Equals(x.Id, CaseId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Test case '{CaseId}' was not found.", nameof(CaseId));

        var existing = tests[index];
        tests[index] = new TestDefinition(
            Request.SampleFile ?? existing.SampleFile,
            Request.ExpectedClassification ?? existing.ExpectedClassification,
            existing.ExpectedSchema,
            Request.ExpectedFields ?? existing.ExpectedFields,
            Request.ExpectedJson ?? existing.ExpectedJson,
            existing.Id,
            Request.Name ?? existing.Name,
            Request.Description ?? existing.Description,
            Request.ExpectedConfidence ?? existing.ExpectedConfidence,
            Request.Tags ?? existing.Tags,
            Request.Enabled ?? existing.Enabled);

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record RemoveTestCaseArtifactChange(string CaseId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (string.IsNullOrWhiteSpace(CaseId)) throw new ArgumentException("Test case id is required.", nameof(CaseId));

        var tests = p.Tests.Where(x => !string.Equals(x.Id, CaseId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (tests.Length == p.Tests.Count)
            throw new ArgumentException($"Test case '{CaseId}' was not found.", nameof(CaseId));

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UploadTestAssetFileArtifactChange(UploadTestAssetRequest Request, DateTimeOffset UploadedAt) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Request);
        var files = p.TestAssetFiles.ToList();
        var file = new TestAssetFileDefinition(Request.FileName, Request.ContentBase64, UploadedAt);

        var index = files.FindIndex(x => string.Equals(x.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) files[index] = file;
        else files.Add(file);

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.ValidationRules, files, p.ReviewSettings);
    }
}

/// <summary>README.md</summary>
public sealed record ReadmeArtifactChange(string Markdown) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m) =>
        new(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, SchemaDocumentation.FromMarkdown(Markdown), p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
}

public sealed record DocumentationArtifactChange(SchemaDocumentation Documentation, string ActorId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Documentation);
        var updated = Documentation.StampAllSections(m.UpdatedDate, string.IsNullOrWhiteSpace(ActorId) ? m.UpdatedBy : ActorId);
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, updated, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

public sealed record UpdateDocumentationSectionArtifactChange(string Section, UpdateDocumentationSectionRequest Request, string ActorId) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (!SchemaDocumentation.TryParseSection(Section, out var section))
            throw new ArgumentException($"Unknown documentation section '{Section}'.", nameof(Section));
        ArgumentNullException.ThrowIfNull(Request);

        var updated = p.Documentation.WithSection(section, Request.Content,
            m.UpdatedDate,
            string.IsNullOrWhiteSpace(Request.LastModifiedBy) ? (string.IsNullOrWhiteSpace(ActorId) ? m.UpdatedBy : ActorId) : Request.LastModifiedBy);

        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, updated, p.Mappings, p.Tests, p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);
    }
}

/// <summary>Package-wide save: replaces every editable artifact at once. Offered in addition to, not instead of, the artifact saves.</summary>
public sealed record PackageContentChange(SavePackageRequest Content) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        if (Content?.Schema is null || Content.Classifier is null || Content.Documentation is null)
            throw new ArgumentException("Schema, classifier and documentation are required.");
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, Content.Schema, Content.Classifier, Content.Documentation, Content.Mappings, Content.Tests, Content.ValidationRules, p.TestAssetFiles, Content.ReviewSettings ?? p.ReviewSettings);
    }
}

/// <summary>Saves one artifact (or the whole package). <see cref="ExpectedVersion"/> is the package version the caller edited (If-Match).</summary>
public sealed record CreateBlankPackageCommand(CreateBlankPackageRequest Request, bool CanManage) : IRequest<SchemaPackageResult>;
/// <param name="NotRenamed">Old field paths that the person said are not renamed: a removal plus a new field.</param>
public sealed record SaveArtifactCommand(string PackageId, string? ExpectedVersion, PackageArtifactChange Change, bool CanManage, bool ConfirmBreakingChanges = false,
    IReadOnlyCollection<string>? NotRenamed = null) : IRequest<SchemaPackageResult>;
public sealed record DuplicatePackageCommand(string PackageId, DuplicatePackageRequest? Request, bool CanManage) : IRequest<SchemaPackageResult>;
public sealed record DuplicatePackageAdvancedCommand(string PackageId, DuplicatePackageAdvancedRequest Request, bool CanManage) : IRequest<SchemaPackageResult>;
public sealed record GetDuplicateTemplateQuery(string PackageId) : IRequest<DuplicationTemplateDto?>;
public sealed record SetPackageEnabledCommand(string PackageId, bool Enabled, bool CanManage) : IRequest<SchemaPackageResult>;
/// <summary>Soft delete: archives the package with who/when/why. Nothing is removed.</summary>
public sealed record ArchivePackageCommand(string PackageId, string? Reason, string ActorId, bool CanManage) : IRequest<SchemaPackageResult>;
public sealed record RestorePackageCommand(string PackageId, bool CanManage) : IRequest<SchemaPackageResult>;
/// <summary>Puts a built-in package back to its shipped definition. Custom packages have no default and are refused.</summary>
public sealed record ResetPackageCommand(string PackageId, bool CanManage, bool ConfirmBreakingChanges = false) : IRequest<SchemaPackageResult>;

public sealed record ValidatePackageResponse(bool IsValid, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, IReadOnlyList<string> Info);
public sealed record ValidatePackageQuery(string PackageId) : IRequest<ValidatePackageResponse?>;

/// <summary>Executes the schema rules of a package against extracted field values (field name to value).</summary>
public sealed record ExecuteSchemaRulesRequest(IReadOnlyDictionary<string, string?>? Values);
public sealed record ExecuteSchemaRulesQuery(string PackageId, ExecuteSchemaRulesRequest Request, string? User) : IRequest<BoldIdp.Domain.SchemaPackages.ValidationResult?>;
public sealed record DocumentationPreviewQuery(string PackageId, DocumentationPreviewRequest Request, bool CanManage) : IRequest<DocumentationPreviewResponse?>;
public sealed record RunTestCasesQuery(string PackageId, RunTestCasesRequest Request, bool CanManage) : IRequest<RunTestCasesResponse?>;
public sealed record GetTestResultsQuery(string PackageId, bool CanManage) : IRequest<RunTestCasesResponse?>;

internal static class PackageRules
{
    public const int MaxArchiveReasonLength = 500;
    public const int MaxDescriptionLength = 500;
    public const int MaxTags = 20;

    /// <summary>Whole-package consistency checks shared by every save and by enable. Returns failure reasons; never throws for invalid content.</summary>
    /// <summary>
    /// The document type a custom package (a duplicate or an import) gets. "Unknown" belongs to the built-in Document Classifier,
    /// the fallback for documents no schema recognises, and the classifier never scores an Unknown package. So a custom copy of it
    /// becomes "Other", a normal custom type that is classified like any other, and only the built-in package is ever the fallback.
    /// </summary>
    public static string CustomDocumentType(string documentType) =>
        string.Equals(documentType?.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase) ? "Other" : documentType!;

    /// <summary>
    /// The classifier a custom copy of the Document Classifier gets. The built-in one matches on nothing by design (it is the
    /// fallback), and only it is exempt from needing a keyword, pattern or rule; a copy is a normal schema and must have one to be
    /// saved, activated, exported and imported again. So when the source is the fallback type and its classifier has no signal,
    /// the copy starts with its own schema name as a keyword, which the user then refines. Any other classifier is kept as is.
    /// </summary>
    public static ClassifierDefinition CustomClassifier(ClassifierDefinition classifier, string sourceDocumentType, string schemaName)
    {
        var fallbackType = string.Equals(sourceDocumentType?.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);
        if (!fallbackType || !ClassifierDefinitionChecks.Check(classifier).Contains(ClassifierDefinitionChecks.NoSignalMessage)) return classifier;
        return new ClassifierDefinition([new KeywordDefinition(schemaName)], classifier.RegexPatterns, classifier.ExamplePhrases, classifier.Threshold,
            classifier.ConfidenceRules, classifier.LlmEscalation, null, classifier.AutoAssignSchema, classifier.ClassificationFields);
    }

    /// <summary>Copies a test for a custom package: it follows the copy's schema name and, when the type changed, its document type.</summary>
    public static TestDefinition DuplicateTest(TestDefinition t, string schemaName, string fromType, string toType) =>
        new(t.SampleFile, string.Equals(t.ExpectedClassification, fromType, StringComparison.OrdinalIgnoreCase) ? toType : t.ExpectedClassification,
            schemaName, t.ExpectedFields, t.ExpectedJson, t.Id, t.Name, t.Description, t.ExpectedConfidence, t.Tags, t.Enabled);

    /// <summary>The prebuilt fallback package for unknown documents.</summary>
    private static bool IsFallbackClassifier(SchemaPackage p) =>
        p.SchemaSource == SchemaSource.System && string.Equals(p.DocumentType, "Unknown", StringComparison.OrdinalIgnoreCase);

    public static List<string> Check(SchemaPackage p)
    {
        var errors = new List<string>();
        if (!string.Equals(p.Schema.SchemaName, p.SchemaName, StringComparison.OrdinalIgnoreCase))
            errors.Add("Schema name must match the package schema name.");
        if (!string.Equals(p.Schema.DocumentType, p.DocumentType, StringComparison.OrdinalIgnoreCase))
            errors.Add("Schema document type must match the package document type.");
        if (p.Schema.Fields.Count == 0)
            errors.Add("A schema needs at least one field.");
        errors.AddRange(SchemaFieldMetadata.Check(p.Schema));
        errors.AddRange(SchemaDefinitionChecks.CheckNamesAndThresholds(p.Schema));
        errors.AddRange(SchemaFieldStructure.Check(p.Schema));
        errors.AddRange(SchemaRuleChecks.Check(p.Schema));
        // The Document Classifier (document type Unknown) is the fallback for documents no other schema matches. It matches on
        // nothing by design, so it needs no keyword, pattern or rule; the other classifier checks (valid patterns) still apply.
        var classifierErrors = ClassifierDefinitionChecks.Check(p.Classifier);
        errors.AddRange(IsFallbackClassifier(p) ? classifierErrors.Where(e => e != ClassifierDefinitionChecks.NoSignalMessage) : classifierErrors);
        errors.AddRange(LlmEscalationRules.Check(p.Classifier.LlmEscalation.Enabled, p.Classifier.LlmEscalation.Threshold, p.Classifier.LlmEscalation.Provider));
        foreach (var mapping in p.Mappings)
        {
            errors.AddRange(MappingDefinitionChecks.Check(mapping));
            errors.AddRange(MappingDefinitionChecks.CheckSchemaReferences(mapping, p.Schema));
        }

        var duplicateDestinations = p.Mappings
            .GroupBy(x => x.Destination)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        foreach (var destination in duplicateDestinations)
            errors.Add($"Duplicate mapping destination: {destination}");

        foreach (var rule in p.ValidationRules)
            errors.AddRange(ValidationRuleDefinitionChecks.Check(rule, p.Schema.Fields));

        var duplicateRuleIds = p.ValidationRules
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        foreach (var ruleId in duplicateRuleIds)
            errors.Add($"Duplicate validation rule id: {ruleId}");

        foreach (var test in p.Tests)
            errors.AddRange(TestDefinitionChecks.CheckReferences(test, p));

        var duplicateTestIds = p.Tests
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        foreach (var testId in duplicateTestIds)
            errors.Add($"Duplicate test case id: {testId}");

        if (p.TestAssetFiles.Count > 0)
        {
            var uploadedNames = p.TestAssetFiles.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var test in p.Tests.Where(t => !uploadedNames.Contains(t.SampleFile)))
                errors.Add($"Sample file '{test.SampleFile}' is not uploaded in test-assets.");
        }

        if (p.Metadata.Description.Length > MaxDescriptionLength)
            errors.Add($"Description is limited to {MaxDescriptionLength} characters.");
        if (p.Metadata.Tags.Count > MaxTags)
            errors.Add($"Tags are limited to {MaxTags} items.");

        errors.AddRange(p.Documentation.CheckValidationErrors());

        return Collapse(errors);
    }

    // The same message from several mappings is shown once with a count, followed by what to do about a missing field.
    private static List<string> Collapse(List<string> errors)
    {
        var result = errors.GroupBy(e => e).Select(g => g.Count() > 1 ? $"{g.Key} (x{g.Count()})" : g.Key).ToList();
        if (errors.Any(e => e.Contains("unknown field", StringComparison.OrdinalIgnoreCase) || e.Contains("Unknown schema field", StringComparison.Ordinal)))
            result.Add("A field is still used by a business rule. Update or remove the rule first, then delete the field.");
        return result;
    }

    public static List<string> CheckCreateRequest(CreateBlankPackageRequest request)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.PackageName)) errors.Add("Package name is required.");
        else
        {
            var trimmed = request.PackageName.Trim();
            if (trimmed.Length < 3 || trimmed.Length > 100)
                errors.Add("Package name must be between 3 and 100 characters.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(trimmed, "^[A-Za-z0-9 _-]{3,100}$"))
                errors.Add("Package name is not valid. Use letters, digits, spaces, underscore and hyphen only.");
        }

        if (!string.IsNullOrEmpty(request.Description) && request.Description.Length > MaxDescriptionLength)
            errors.Add($"Description is limited to {MaxDescriptionLength} characters.");
        if (request.Tags is { Count: > MaxTags })
            errors.Add($"Tags are limited to {MaxTags} items.");
        if (string.IsNullOrWhiteSpace(request.DocumentCategory))
            errors.Add("Document category is required.");
        return errors;
    }

    public static List<string> CheckAdvancedDuplicateRequest(DuplicatePackageAdvancedRequest request)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("Duplication request is required.");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(request.NewPackageName)) errors.Add("Package name is required.");
        else
        {
            var trimmed = request.NewPackageName.Trim();
            if (trimmed.Length < 3 || trimmed.Length > 100)
                errors.Add("Package name must be between 3 and 100 characters.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(trimmed, "^[A-Za-z0-9 _-]{3,100}$"))
                errors.Add("Package name is not valid. Use letters, digits, spaces, underscore and hyphen only.");
        }

        if (!string.IsNullOrEmpty(request.NewPackageDescription) && request.NewPackageDescription.Length > MaxDescriptionLength)
            errors.Add($"Description is limited to {MaxDescriptionLength} characters.");
        if (request.NewPackageTags is { Count: > MaxTags })
            errors.Add($"Tags are limited to {MaxTags} items.");
        if (string.IsNullOrWhiteSpace(request.NewPackageCategory))
            errors.Add("Document category is required.");

        return errors;
    }

    public static async Task<(SchemaPackageRecord? Record, SchemaPackageResult? Failure)> LoadAsync(ISchemaPackageRepository repo, string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id)) return (null, SchemaPackageResult.Fail(SchemaPackageOutcome.NotFound, "Package not found."));
        var record = await repo.GetAsync(new PackageId(id), ct);
        return record is null
            ? (null, SchemaPackageResult.Fail(SchemaPackageOutcome.NotFound, "Package not found."))
            : (record, null);
    }

    /// <summary>Loads a package that may be edited: it must exist and not be archived. System packages are editable; they just cannot be archived.</summary>
    public static async Task<(SchemaPackageRecord? Record, SchemaPackageResult? Failure)> LoadMutableAsync(ISchemaPackageRepository repo, string id, CancellationToken ct)
    {
        var (record, failure) = await LoadAsync(repo, id, ct);
        if (failure is not null) return (null, failure);
        if (record!.IsArchived) return (null, ArchivedFailure());
        return (record, null);
    }

    public static SchemaPackageResult SystemImmutable() =>
        SchemaPackageResult.Fail(SchemaPackageOutcome.Immutable, "System packages cannot be deleted.");

    public static SchemaPackageResult ArchivedFailure() =>
        SchemaPackageResult.Fail(SchemaPackageOutcome.Archived, "The package is archived. Restore it first.");

    public static SchemaPackageResult ConcurrentChange() =>
        SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, "The package was changed by someone else. Reload it and try again.");

    public static string BumpPatch(PackageVersion v)
    {
        var parts = v.Value.Split('.');
        return $"{parts[0]}.{parts[1]}.{int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) + 1}";
    }

    public static string BumpMinor(SchemaVersion v)
    {
        var parts = v.Value.Split('.');
        return $"{parts[0]}.{int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) + 1}";
    }

    public const int MaxPackageNameLength = 100;

    /// <summary>Structured audit event for a package lifecycle or artifact change (Created, Artifact Updated, Exported).</summary>
    public static void AuditPackage(ILogger? logger, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context, string packageId, string action, string detail, DateTimeOffset at) =>
        logger?.LogInformation("Audit: Package {Action}. PackageId={PackageId} Detail={Detail} User={User} Timestamp={Timestamp:o}",
            action, packageId, detail, context?.UserName ?? context?.UserId?.ToString() ?? "unknown", at);

    /// <summary>Structured audit event for a classifier lifecycle change (Created, Updated, Imported, Duplicated, Restored).</summary>
    public static void AuditClassifier(ILogger? logger, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context, string packageId, string action, DateTimeOffset at) =>
        logger?.LogInformation("Audit: Classifier {Action}. PackageId={PackageId} User={User} Timestamp={Timestamp:o}",
            action, packageId, context?.UserName ?? context?.UserId?.ToString() ?? "unknown", at);

    public static void AuditRules(ILogger? logger, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context, string packageId, string action, string ruleId, DateTimeOffset at) =>
        logger?.LogInformation("Audit: Schema Rule {Action}. PackageId={PackageId} RuleId={RuleId} User={User} Timestamp={Timestamp:o}",
            action, packageId, ruleId, context?.UserName ?? context?.UserId?.ToString() ?? "unknown", at);

    /// <summary>Structured audit event for a package duplication (source id, new id, generated name, user, timestamp).</summary>
    public static void AuditDuplicated(ILogger? logger, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context, string sourceId, string newId, string name, DateTimeOffset at) =>
        logger?.LogInformation("Audit: Package Duplicated. SourcePackageId={SourcePackageId} NewPackageId={NewPackageId} GeneratedName={GeneratedName} User={User} Timestamp={Timestamp:o}",
            sourceId, newId, name, context?.UserName ?? context?.UserId?.ToString() ?? "unknown", at);

    /// <summary>
    /// Server-owned duplicate naming: "X Copy", "X Copy (2)", "X Copy (3)"... Comparison is case-insensitive. Duplicating a copy
    /// continues the original's sequence instead of stacking suffixes. The root is trimmed so the result fits the name limit.
    /// </summary>
    public static string NextCopyName(IEnumerable<SchemaPackageRecord> active, string sourceName)
    {
        var root = System.Text.RegularExpressions.Regex.Replace(sourceName.Trim(), @"\s+Copy(\s+\(\d+\))?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        if (root.Length == 0) root = sourceName.Trim();
        var taken = new HashSet<string>(active.Select(r => r.Package.SchemaName), StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? " Copy" : $" Copy ({n})";
            var head = root.Length + suffix.Length > MaxPackageNameLength ? root[..(MaxPackageNameLength - suffix.Length)].TrimEnd() : root;
            var candidate = head + suffix;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    public static bool NameTaken(IEnumerable<SchemaPackageRecord> active, string schemaName, PackageId? except = null) =>
        active.Any(r => (except is null || r.Package.PackageId != except) && string.Equals(r.Package.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
}

public sealed class CreateBlankPackageCommandHandler : IRequestHandler<CreateBlankPackageCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;
    private readonly IPackageIdGenerator _ids;

    private readonly ILogger<CreateBlankPackageCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public CreateBlankPackageCommandHandler(ISchemaPackageRepository packages, TimeProvider clock, IPackageIdGenerator ids,
        ILogger<CreateBlankPackageCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    {
        _packages = packages;
        _clock = clock;
        _ids = ids;
        _logger = logger;
        _context = context;
    }

    public async Task<SchemaPackageResult> Handle(CreateBlankPackageCommand request, CancellationToken ct)
    {
        var errors = PackageRules.CheckCreateRequest(request.Request);
        if (errors.Count > 0)
            return new SchemaPackageResult(SchemaPackageOutcome.Invalid, null, errors);

        var name = request.Request.PackageName.Trim();
        if (PackageRules.NameTaken(await _packages.ListAsync(false, ct), name))
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"A package named '{name}' already exists.");

        var now = _clock.GetUtcNow();
        var documentType = request.Request.DocumentCategory.Trim();
        // A new custom schema is active by default and leaves other schemas of the same type unchanged.
        var metadata = new PackageMetadata(
            _ids.Next(),
            new PackageVersion("1.0.0"),
            new SchemaVersion("1.0"),
            now,
            now,
            SchemaSource.TenantDefined,
            true,
            request.Request.Description?.Trim() ?? string.Empty,
            request.Request.DocumentCategory.Trim(),
            request.Request.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [],
            "user",
            "user");

        // Starter content so the package passes the activation checks: one field and the schema name as a classifier keyword.
        // Both are edited in the workspace like any other field or keyword.
        var schema = new SchemaDefinition(name, documentType, [new FieldDefinition("DocumentNumber", FieldDataType.String, false, null, 1, "Document Number")]);
        var classifier = new ClassifierDefinition(
            [new KeywordDefinition(name)], [], [], 0.5, [], LlmEscalationDefinition.Disabled,
            classificationFields: [new ClassificationFieldDefinition("DocumentNumber", true, ClassificationWeight.Medium)]);
        var package = new SchemaPackage(metadata, documentType, name, schema, classifier, new SchemaDocumentation(), [], [], [], [], ReviewSettingsDefinition.ForNewSchema());

        package = package.WithSchema(BoldIdp.Application.SchemaPackages.SchemaFieldIds.Ensure(package.Schema));
        await _packages.AddAsync(package, ct);
        PackageRules.AuditClassifier(_logger, _context, package.PackageId.Value, "Created", package.UpdatedDate);
        PackageRules.AuditPackage(_logger, _context, package.PackageId.Value, "Created", "blank", package.UpdatedDate);
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(new SchemaPackageRecord(package), request.CanManage));
    }
}

public sealed class SaveArtifactCommandHandler : IRequestHandler<SaveArtifactCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;

    private readonly ILogger<SaveArtifactCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;

    public SaveArtifactCommandHandler(ISchemaPackageRepository packages, TimeProvider clock,
        ILogger<SaveArtifactCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null,
        BoldIdp.Domain.IDocumentRepository? documents = null)
    { _packages = packages; _clock = clock; _logger = logger; _context = context; _documents = documents; }

    public async Task<SchemaPackageResult> Handle(SaveArtifactCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadMutableAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        var existing = record!.Package;

        if (string.IsNullOrWhiteSpace(request.ExpectedVersion))
            return SchemaPackageResult.Fail(SchemaPackageOutcome.PreconditionRequired, "If-Match with the current package version is required.");
        if (!string.Equals(request.ExpectedVersion, existing.PackageVersion.Value, StringComparison.Ordinal))
            return SchemaPackageResult.Fail(SchemaPackageOutcome.VersionMismatch,
                $"The package is at version {existing.PackageVersion.Value}, not {request.ExpectedVersion}. Reload it and try again.");

        SchemaPackage candidate;
        try
        {
            candidate = request.Change.Apply(existing, existing.Metadata);
        }
        catch (ArgumentException ex)
        {
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Invalid, ex.Message);
        }

        // Saving identical content changes nothing: no version bump, no new modified date.
        if (candidate.Equals(existing))
            return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(record, request.CanManage));

        // Fields renamed or removed are renamed or dropped in the package's own export mapping, validation rules, tests and
        // classification fields, so those never block the save.
        var fieldChanges = candidate.Schema.Equals(existing.Schema)
            ? []
            : BoldIdp.Application.SchemaPackages.SchemaChangeAnalyzer.FindChanges(existing.Schema, candidate.Schema, request.NotRenamed);
        candidate = BoldIdp.Application.SchemaPackages.PackageFieldReferences.Reconcile(candidate, fieldChanges);

        var errors = PackageRules.Check(candidate);
        if (errors.Count > 0) return new SchemaPackageResult(SchemaPackageOutcome.Invalid, null, errors);

        // A removed, renamed or retyped field affects documents already processed; it needs the caller's explicit confirmation.
        // With no document processed for this schema there is nothing to affect, so the edit goes through. Without a document store, ask.
        if (!request.ConfirmBreakingChanges)
        {
            var breaking = BoldIdp.Application.SchemaPackages.SchemaChangeAnalyzer.FindBreakingChanges(existing.Schema, candidate.Schema);
            if (breaking.Count > 0 && (_documents is null || await _documents.AnyForSchemaAsync(existing.SchemaName, ct))) return new SchemaPackageResult(SchemaPackageOutcome.BreakingChange, null, breaking);
        }

        // Every content change bumps the package patch version. A changed field contract also bumps the schema minor version (D8).
        var metadata = existing.Metadata with
        {
            PackageVersion = new PackageVersion(PackageRules.BumpPatch(existing.PackageVersion)),
            UpdatedDate = _clock.GetUtcNow()
        };
        if (!candidate.Schema.Equals(existing.Schema))
            metadata = metadata with { SchemaVersion = new SchemaVersion(PackageRules.BumpMinor(existing.SchemaVersion)) };

        var saved = BoldIdp.Application.SchemaPackages.PackageFieldReferences.Reconcile(request.Change.Apply(existing, metadata), fieldChanges);
        // Every field leaves with a permanent id, so the next save tells a rename from a removal without asking.
        saved = saved.WithSchema(BoldIdp.Application.SchemaPackages.SchemaFieldIds.Ensure(saved.Schema));
        var replacement = record with { Package = saved };
        if (!await _packages.ReplaceAsync(record, replacement, ct)) return PackageRules.ConcurrentChange();
        PackageRules.AuditPackage(_logger, _context, existing.PackageId.Value, "Artifact Updated",
            $"{request.Change.GetType().Name.Replace("ArtifactChange", "")};version={replacement.Package.PackageVersion.Value}", replacement.Package.UpdatedDate);
        AuditRuleChanges(existing, replacement.Package);
        if (!replacement.Package.Classifier.Equals(existing.Classifier))
            PackageRules.AuditClassifier(_logger, _context, existing.PackageId.Value, "Updated", replacement.Package.UpdatedDate);
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(replacement, request.CanManage)) with
        {
            FieldChanges = fieldChanges,
            SchemaName = existing.SchemaName,
            FromSchemaVersion = existing.SchemaVersion.Value,
            ToSchemaVersion = replacement.Package.SchemaVersion.Value,
            Schema = replacement.Package.Schema,
        };
    }

    private void AuditRuleChanges(SchemaPackage before, SchemaPackage after)
    {
        var old = before.Schema.Rules.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var now = after.Schema.Rules.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var at = after.UpdatedDate;
        var id = after.PackageId.Value;
        foreach (var r in now.Values)
        {
            if (!old.TryGetValue(r.Id, out var prev)) PackageRules.AuditRules(_logger, _context, id, "Created", r.Id, at);
            else if (!prev.Equals(r)) PackageRules.AuditRules(_logger, _context, id, "Updated", r.Id, at);
        }

        foreach (var r in old.Values.Where(r => !now.ContainsKey(r.Id)))
            PackageRules.AuditRules(_logger, _context, id, "Deleted", r.Id, at);
    }
}

public sealed class SetPackageEnabledCommandHandler : IRequestHandler<SetPackageEnabledCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;

    public SetPackageEnabledCommandHandler(ISchemaPackageRepository packages, TimeProvider clock) { _packages = packages; _clock = clock; }

    public async Task<SchemaPackageResult> Handle(SetPackageEnabledCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        if (record!.IsArchived) return PackageRules.ArchivedFailure();
        var existing = record.Package;
        if (existing.Enabled == request.Enabled)
            return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(record, request.CanManage));

        var now = _clock.GetUtcNow();
        if (request.Enabled)
        {
            var errors = PackageRules.Check(existing);
            if (errors.Count > 0) return new SchemaPackageResult(SchemaPackageOutcome.Conflict, null, errors);
        }

        var updated = new SchemaPackage(existing.Metadata with { Enabled = request.Enabled, UpdatedDate = now },
            existing.DocumentType, existing.SchemaName, existing.Schema, existing.Classifier, existing.Documentation, existing.Mappings, existing.Tests, existing.ValidationRules, existing.TestAssetFiles, existing.ReviewSettings);
        var replacement = record with { Package = updated };
        if (!await _packages.ReplaceAsync(record, replacement, ct)) return PackageRules.ConcurrentChange();
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(replacement, request.CanManage));
    }
}

public sealed class DuplicatePackageCommandHandler : IRequestHandler<DuplicatePackageCommand, SchemaPackageResult>
{
    private const int MaxNameAttempts = 20;
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;
    private readonly IPackageIdGenerator _ids;
    private readonly ILogger<DuplicatePackageCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public DuplicatePackageCommandHandler(ISchemaPackageRepository packages, TimeProvider clock, IPackageIdGenerator ids,
        ILogger<DuplicatePackageCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    { _packages = packages; _clock = clock; _ids = ids; _logger = logger; _context = context; }

    public async Task<SchemaPackageResult> Handle(DuplicatePackageCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        if (record!.IsArchived) return PackageRules.ArchivedFailure();
        var source = record.Package;

        var explicitName = string.IsNullOrWhiteSpace(request.Request?.SchemaName) ? null : request.Request!.SchemaName!.Trim();
        if (request.Request?.Description?.Trim().Length > PackageRules.MaxDescriptionLength)
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Invalid, $"Description is limited to {PackageRules.MaxDescriptionLength} characters.");

        // The server owns auto-naming. If a concurrent duplicate takes the chosen name first, the repository rejects the add
        // atomically and the next free name is picked.
        for (var attempt = 0; attempt < MaxNameAttempts; attempt++)
        {
            var active = await _packages.ListAsync(false, ct);
            var name = explicitName ?? PackageRules.NextCopyName(active, source.SchemaName);
            if (PackageRules.NameTaken(active, name))
                return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"A package named '{name}' already exists.");

            var now = _clock.GetUtcNow();
            // The copy is tenant-defined and active by default; same-type packages are left unchanged.
            var metadata = new PackageMetadata(_ids.Next(), new PackageVersion("1.0.0"), source.SchemaVersion, now, now, SchemaSource.TenantDefined, true,
                string.IsNullOrWhiteSpace(request.Request?.Description) ? source.Metadata.Description : request.Request!.Description!.Trim(),
                source.Metadata.Category, source.Metadata.Tags, source.Metadata.CreatedBy, source.Metadata.UpdatedBy,
                source.PackageId, now);
            SchemaPackage copy;
            try
            {
                var documentType = PackageRules.CustomDocumentType(source.DocumentType);
                var schema = new SchemaDefinition(name, documentType, source.Schema.Fields, source.Schema.Rules);
                // Tests name the schema they expect, so they follow the copy's new name (and its type, when that changed).
                var tests = source.Tests.Select(t => PackageRules.DuplicateTest(t, name, source.DocumentType, documentType)).ToList();
                var classifier = PackageRules.CustomClassifier(source.Classifier, source.DocumentType, name);
                copy = new SchemaPackage(metadata, documentType, name, schema, classifier, source.Documentation, source.Mappings, tests, source.ValidationRules, source.TestAssetFiles,
                    ReviewSettingsDefinition.ForNewSchema(source.ReviewSettings));
            }
            catch (ArgumentException ex)
            {
                return SchemaPackageResult.Fail(SchemaPackageOutcome.Invalid, ex.Message);
            }

            try { await _packages.AddAsync(copy, ct); }
            catch (DuplicatePackageNameException) when (explicitName is null) { continue; }
            catch (DuplicatePackageNameException) { return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"A package named '{name}' already exists."); }

            PackageRules.AuditDuplicated(_logger, _context, source.PackageId.Value, copy.PackageId.Value, name, now);
            PackageRules.AuditClassifier(_logger, _context, copy.PackageId.Value, "Duplicated", now);
            return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(new SchemaPackageRecord(copy), request.CanManage));
        }

        return PackageRules.ConcurrentChange();
    }
}

public sealed class DuplicatePackageAdvancedCommandHandler : IRequestHandler<DuplicatePackageAdvancedCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;
    private readonly IPackageIdGenerator _ids;

    private readonly ILogger<DuplicatePackageAdvancedCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public DuplicatePackageAdvancedCommandHandler(ISchemaPackageRepository packages, TimeProvider clock, IPackageIdGenerator ids,
        ILogger<DuplicatePackageAdvancedCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    {
        _packages = packages;
        _clock = clock;
        _ids = ids;
        _logger = logger;
        _context = context;
    }

    public async Task<SchemaPackageResult> Handle(DuplicatePackageAdvancedCommand request, CancellationToken ct)
    {
        var errors = PackageRules.CheckAdvancedDuplicateRequest(request.Request);
        if (errors.Count > 0)
            return new SchemaPackageResult(SchemaPackageOutcome.Invalid, null, errors);

        var (record, failure) = await PackageRules.LoadAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        if (record!.IsArchived) return PackageRules.ArchivedFailure();
        var source = record.Package;

        var name = request.Request.NewPackageName.Trim();
        if (PackageRules.NameTaken(await _packages.ListAsync(false, ct), name))
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"A package named '{name}' already exists.");

        var now = _clock.GetUtcNow();
        var packageVersion = request.Request.ResetVersion ? new PackageVersion("1.0.0") : source.PackageVersion;
        var schemaVersion = request.Request.ResetVersion ? new SchemaVersion("1.0") : source.SchemaVersion;

        var metadata = new PackageMetadata(
            _ids.Next(),
            packageVersion,
            schemaVersion,
            now,
            now,
            SchemaSource.TenantDefined,
            true,
            request.Request.NewPackageDescription?.Trim() ?? source.Metadata.Description,
            request.Request.NewPackageCategory?.Trim() ?? source.Metadata.Category,
            request.Request.NewPackageTags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? source.Metadata.Tags,
            request.Request.ResetMetadata ? "user" : source.Metadata.CreatedBy,
            request.Request.ResetMetadata ? "user" : source.Metadata.UpdatedBy,
            source.PackageId,
            now);

        SchemaDefinition schema;
        ClassifierDefinition classifier;
        IReadOnlyList<MappingDefinition> mappings;
        IReadOnlyList<ValidationRuleDefinition> validationRules;
        SchemaDocumentation documentation;
        IReadOnlyList<TestDefinition> tests;
        IReadOnlyList<TestAssetFileDefinition> testAssetFiles;

        var documentType = PackageRules.CustomDocumentType(source.DocumentType);
        if (request.Request.CopySchema)
            schema = new SchemaDefinition(name, documentType, source.Schema.Fields, source.Schema.Rules);
        else
            schema = new SchemaDefinition(name, documentType, []);

        // Without a copied classifier the new package still needs one signal to be valid, so it starts from its document type.
        classifier = request.Request.CopyClassifier
            ? PackageRules.CustomClassifier(source.Classifier, source.DocumentType, name)
            : new ClassifierDefinition([new KeywordDefinition(documentType)], [], [], 0.5, [], LlmEscalationDefinition.Disabled);

        mappings = request.Request.CopyMapping ? source.Mappings : [];
        validationRules = request.Request.CopyValidation ? source.ValidationRules : [];
        documentation = request.Request.CopyDocumentation ? source.Documentation : new SchemaDocumentation();

        if (request.Request.CopyTests)
        {
            tests = source.Tests.Select(t => PackageRules.DuplicateTest(t, name, source.DocumentType, documentType)).ToList();
        }
        else tests = [];

        testAssetFiles = request.Request.CopyTestAssetFiles ? source.TestAssetFiles : [];

        SchemaPackage copy;
        try
        {
            copy = new SchemaPackage(metadata, documentType, name, schema, classifier, documentation, mappings, tests, validationRules, testAssetFiles,
                ReviewSettingsDefinition.ForNewSchema(request.Request.CopyValidation ? source.ReviewSettings : null));
        }
        catch (ArgumentException ex)
        {
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Invalid, ex.Message);
        }

        var semanticErrors = PackageRules.Check(copy);
        if (semanticErrors.Count > 0)
            return new SchemaPackageResult(SchemaPackageOutcome.Invalid, null, semanticErrors);

        try { await _packages.AddAsync(copy, ct); }
        catch (DuplicatePackageNameException) { return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"A package named '{name}' already exists."); }
        PackageRules.AuditDuplicated(_logger, _context, source.PackageId.Value, copy.PackageId.Value, name, now);
        PackageRules.AuditClassifier(_logger, _context, copy.PackageId.Value, "Duplicated", now);
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(new SchemaPackageRecord(copy), request.CanManage));
    }
}

public sealed class GetDuplicateTemplateQueryHandler : IRequestHandler<GetDuplicateTemplateQuery, DuplicationTemplateDto?>
{
    private readonly ISchemaPackageRepository _packages;

    public GetDuplicateTemplateQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<DuplicationTemplateDto?> Handle(GetDuplicateTemplateQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null || record.IsArchived) return null;

        var source = record.Package;
        return new DuplicationTemplateDto(
            source.PackageId.Value,
            source.SchemaName,
            PackageRules.NextCopyName(await _packages.ListAsync(false, ct), source.SchemaName),
            true,
            new ArtifactCopyOptionsDto(true, true, true, true, true, true, true));
    }
}

public sealed class ArchivePackageCommandHandler : IRequestHandler<ArchivePackageCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;

    public ArchivePackageCommandHandler(ISchemaPackageRepository packages, TimeProvider clock) { _packages = packages; _clock = clock; }

    /// <summary>
    /// Soft delete. Only non-system packages can be archived, and the audit trail (who, when, why) is kept. An active package is
    /// deactivated as part of the delete, so it stops handling its document type; restoring brings it back disabled.
    /// </summary>
    public async Task<SchemaPackageResult> Handle(ArchivePackageCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        if (record!.Package.SchemaSource == SchemaSource.System) return PackageRules.SystemImmutable();
        if (record.IsArchived) return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(record, request.CanManage));

        var reason = request.Reason?.Trim();
        if (reason is { Length: > PackageRules.MaxArchiveReasonLength })
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Invalid, $"The reason is limited to {PackageRules.MaxArchiveReasonLength} characters.");

        var now = _clock.GetUtcNow();
        var package = record.Package;
        if (package.Enabled)
            package = new SchemaPackage(package.Metadata with { Enabled = false, UpdatedDate = now },
                package.DocumentType, package.SchemaName, package.Schema, package.Classifier, package.Documentation, package.Mappings, package.Tests, package.ValidationRules, package.TestAssetFiles, package.ReviewSettings);

        var replacement = record with { Package = package, Archive = new SchemaPackageArchive(now, request.ActorId, string.IsNullOrEmpty(reason) ? null : reason) };
        if (!await _packages.ReplaceAsync(record, replacement, ct)) return PackageRules.ConcurrentChange();
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(replacement, request.CanManage));
    }
}

public sealed class RestorePackageCommandHandler : IRequestHandler<RestorePackageCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;

    private readonly TimeProvider? _clock;
    private readonly ILogger<RestorePackageCommandHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public RestorePackageCommandHandler(ISchemaPackageRepository packages, TimeProvider? clock = null,
        ILogger<RestorePackageCommandHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    { _packages = packages; _clock = clock; _logger = logger; _context = context; }

    /// <summary>Un-archives a package. It comes back disabled; enabling it is a separate, validated step.</summary>
    public async Task<SchemaPackageResult> Handle(RestorePackageCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        if (!record!.IsArchived) return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(record, request.CanManage));

        if (PackageRules.NameTaken(await _packages.ListAsync(false, ct), record.Package.SchemaName, record.Package.PackageId))
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Conflict, $"An active package named '{record.Package.SchemaName}' already exists.");

        var replacement = record with { Archive = null };
        if (!await _packages.ReplaceAsync(record, replacement, ct)) return PackageRules.ConcurrentChange();
        PackageRules.AuditClassifier(_logger, _context, record.Package.PackageId.Value, "Restored", (_clock ?? TimeProvider.System).GetUtcNow());
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(replacement, request.CanManage));
    }
}

public sealed class ResetPackageCommandHandler : IRequestHandler<ResetPackageCommand, SchemaPackageResult>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly ISchemaPackageSource _defaults;
    private readonly TimeProvider _clock;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;

    public ResetPackageCommandHandler(ISchemaPackageRepository packages, ISchemaPackageSource defaults, TimeProvider clock,
        BoldIdp.Domain.IDocumentRepository? documents = null)
    { _packages = packages; _defaults = defaults; _clock = clock; _documents = documents; }

    public async Task<SchemaPackageResult> Handle(ResetPackageCommand request, CancellationToken ct)
    {
        var (record, failure) = await PackageRules.LoadMutableAsync(_packages, request.PackageId, ct);
        if (failure is not null) return failure;
        var existing = record!.Package;

        var shipped = existing.SchemaSource == SchemaSource.System
            ? _defaults.GetAll().FirstOrDefault(p => p.PackageId == existing.PackageId)
            : null;
        if (shipped is null)
            return SchemaPackageResult.Fail(SchemaPackageOutcome.Immutable, "Only built-in schemas have a default to reset to.");

        // Keep the package's identity and on/off state; everything that defines the schema comes back from the shipped definition.
        var content = shipped.Metadata with { Enabled = existing.Enabled, CreatedDate = existing.CreatedDate };
        var candidate = new SchemaPackage(content, shipped.DocumentType, shipped.SchemaName, shipped.Schema, shipped.Classifier,
            shipped.Documentation, shipped.Mappings, shipped.Tests, shipped.ValidationRules, shipped.TestAssetFiles, shipped.ReviewSettings);

        var unchanged = new SchemaPackage(existing.Metadata, candidate.DocumentType, candidate.SchemaName, candidate.Schema, candidate.Classifier,
            candidate.Documentation, candidate.Mappings, candidate.Tests, candidate.ValidationRules, candidate.TestAssetFiles, candidate.ReviewSettings);
        if (unchanged.Equals(existing))
            return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(record, request.CanManage));

        if (!request.ConfirmBreakingChanges)
        {
            var breaking = SchemaChangeAnalyzer.FindBreakingChanges(existing.Schema, candidate.Schema);
            if (breaking.Count > 0 && (_documents is null || await _documents.AnyForSchemaAsync(existing.SchemaName, ct)))
                return new SchemaPackageResult(SchemaPackageOutcome.BreakingChange, null, breaking);
        }

        var metadata = existing.Metadata with
        {
            PackageVersion = new PackageVersion(PackageRules.BumpPatch(existing.PackageVersion)),
            UpdatedDate = _clock.GetUtcNow()
        };
        if (!candidate.Schema.Equals(existing.Schema))
            metadata = metadata with { SchemaVersion = new SchemaVersion(PackageRules.BumpMinor(existing.SchemaVersion)) };

        var replacement = record with
        {
            Package = new SchemaPackage(metadata, candidate.DocumentType, candidate.SchemaName, candidate.Schema, candidate.Classifier,
                candidate.Documentation, candidate.Mappings, candidate.Tests, candidate.ValidationRules, candidate.TestAssetFiles, candidate.ReviewSettings)
        };
        if (!await _packages.ReplaceAsync(record, replacement, ct)) return PackageRules.ConcurrentChange();
        return SchemaPackageResult.Ok(SchemaPackageMapper.ToDetail(replacement, request.CanManage));
    }
}

public sealed class ValidatePackageQueryHandler : IRequestHandler<ValidatePackageQuery, ValidatePackageResponse?>
{
    private readonly ISchemaPackageRepository _packages;

    public ValidatePackageQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<ValidatePackageResponse?> Handle(ValidatePackageQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var errors = PackageRules.Check(record.Package);
        var warnings = new List<string>();
        if (record.Package.Tests.Count < 3)
            warnings.Add("Only a small test asset set is configured; at least three test assets are recommended.");

        return new ValidatePackageResponse(errors.Count == 0, errors, warnings, []);
    }
}

public sealed class ExecuteSchemaRulesQueryHandler : IRequestHandler<ExecuteSchemaRulesQuery, BoldIdp.Domain.SchemaPackages.ValidationResult?>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;
    private readonly ILogger<ExecuteSchemaRulesQueryHandler>? _logger;
    private readonly BoldIdp.Application.Reviews.Audit.IAuditRequestContext? _context;

    public ExecuteSchemaRulesQueryHandler(ISchemaPackageRepository packages, TimeProvider clock,
        ILogger<ExecuteSchemaRulesQueryHandler>? logger = null, BoldIdp.Application.Reviews.Audit.IAuditRequestContext? context = null)
    { _packages = packages; _clock = clock; _logger = logger; _context = context; }

    public async Task<BoldIdp.Domain.SchemaPackages.ValidationResult?> Handle(ExecuteSchemaRulesQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var result = SchemaRuleEvaluator.Evaluate(record.Package.Schema, request.Request?.Values ?? new Dictionary<string, string?>());
        PackageRules.AuditRules(_logger, _context, record.Package.PackageId.Value, "Validation Executed", $"errors={result.Errors.Count};warnings={result.Warnings.Count}", _clock.GetUtcNow());
        return result;
    }
}

internal static class TestExecutionStore
{
    private static readonly Dictionary<string, RunTestCasesResponse> Results = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static void Set(string packageId, RunTestCasesResponse response)
    {
        lock (Gate) Results[packageId] = response;
    }

    public static RunTestCasesResponse? Get(string packageId)
    {
        lock (Gate) return Results.TryGetValue(packageId, out var value) ? value : null;
    }
}

public sealed class DocumentationPreviewQueryHandler : IRequestHandler<DocumentationPreviewQuery, DocumentationPreviewResponse?>
{
    private readonly ISchemaPackageRepository _packages;

    public DocumentationPreviewQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<DocumentationPreviewResponse?> Handle(DocumentationPreviewQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var source = record.Package.Documentation;
        var sections = source;
        if (request.Request.Sections is { Count: > 0 })
        {
            foreach (var (sectionKey, content) in request.Request.Sections)
            {
                if (!SchemaDocumentation.TryParseSection(sectionKey, out var section))
                    throw new ArgumentException($"Unknown documentation section '{sectionKey}'.", nameof(request));
                sections = sections.WithSection(section, content, record.Package.UpdatedDate, record.Package.Metadata.UpdatedBy);
            }
        }

        var markdown = sections.ToMarkdown();
        var encoded = System.Net.WebUtility.HtmlEncode(markdown);
        return new DocumentationPreviewResponse($"<article><pre>{encoded}</pre></article>");
    }
}

public sealed class RunTestCasesQueryHandler : IRequestHandler<RunTestCasesQuery, RunTestCasesResponse?>
{
    private readonly ISchemaPackageRepository _packages;

    public RunTestCasesQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<RunTestCasesResponse?> Handle(RunTestCasesQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), ct);
        if (record is null) return null;

        var package = record.Package;
        var filter = request.Request.TestCaseIds?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cases = filter is { Count: > 0 } ? package.Tests.Where(x => filter.Contains(x.Id)).ToArray() : package.Tests.Where(x => x.Enabled).ToArray();

        var results = cases.Select(test =>
        {
            var errors = TestDefinitionChecks.CheckReferences(test, package).ToList();
            var passed = errors.Count == 0;
            return new TestExecutionResultDto(
                test.Id,
                test.Name,
                passed,
                test.ExpectedClassification,
                test.ExpectedConfidence,
                test.ExpectedFields,
                test.ExpectedFields,
                errors,
                TimeSpan.Zero);
        }).ToArray();

        var response = new RunTestCasesResponse(DateTimeOffset.UtcNow, results);
        TestExecutionStore.Set(package.PackageId.Value, response);
        return response;
    }
}

public sealed class GetTestResultsQueryHandler : IRequestHandler<GetTestResultsQuery, RunTestCasesResponse?>
{
    public Task<RunTestCasesResponse?> Handle(GetTestResultsQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return Task.FromResult<RunTestCasesResponse?>(null);
        return Task.FromResult(TestExecutionStore.Get(request.PackageId));
    }
}
