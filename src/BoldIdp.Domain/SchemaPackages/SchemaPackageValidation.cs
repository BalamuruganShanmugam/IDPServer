using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>One file of an in-memory package file set (FR-7L). Path is package-relative; Content is text. No I/O is involved.</summary>
public sealed record SchemaPackageFile(string Path, string Content);

/// <summary>Deterministic validation error codes. Callers must match on the code, never on message text.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SchemaPackageValidationErrorCode>))]
public enum SchemaPackageValidationErrorCode
{
    NoFiles = 0,
    MissingRequiredFile,
    UnexpectedEntry,
    PathTraversal,
    AbsolutePath,
    InvalidPath,
    DuplicateEntry,
    TooManyFiles,
    FileTooLarge,
    PackageTooLarge,
    JsonTooLarge,
    JsonTooDeep,
    MalformedJson,
    MetadataMissing,
    InvalidMetadata,
    InvalidPackageVersion,
    InvalidSchemaVersion,
    InvalidSchema,
    SchemaNoFields,
    DuplicateFieldName,
    DuplicateDisplayOrder,
    InvalidFieldPattern,
    InvalidClassifier,
    InvalidRegex,
    UnsafeRegex,
    InvalidMapping,
    UnknownMappingSchemaField,
    InvalidValidationRule,
    UnknownValidationRuleField,
    InvalidTest,
    TestClassificationMismatch,
    TestSchemaMismatch,
    UnknownTestField,
    UnknownDocumentType,
    DocumentTypeMismatch,
    ImportedSourceSystem,
    SystemPackageOverwrite,
    InvalidDocumentation,
    ValidationFailed
}

/// <summary>Area of the package a validation error belongs to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SchemaPackageValidationCategory>))]
public enum SchemaPackageValidationCategory
{
    Structure,
    Security,
    Limits,
    Json,
    Version,
    Source,
    Schema,
    Classifier,
    Mapping,
    ValidationRule,
    Test,
    DocumentType,
    Documentation
}

/// <summary>Severity of a validation finding. Only errors make a package invalid.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SchemaPackageValidationSeverity>))]
public enum SchemaPackageValidationSeverity
{
    Error,
    Warning
}

/// <summary>A coded validation finding (FR-7L). Target is the package-relative file or item the finding refers to.</summary>
public sealed record SchemaPackageValidationError(
    SchemaPackageValidationErrorCode Code,
    string Message,
    string Target,
    SchemaPackageValidationCategory Category,
    SchemaPackageValidationSeverity Severity = SchemaPackageValidationSeverity.Error);

/// <summary>Outcome of validating a package. Invalid input is reported here, never thrown.</summary>
public sealed record SchemaPackageValidationResult
{
    [JsonConstructor]
    public SchemaPackageValidationResult(
        IReadOnlyList<SchemaPackageValidationError>? errors,
        IReadOnlyList<SchemaPackageValidationError>? warnings = null)
    {
        var all = (errors ?? []).Concat(warnings ?? []).Where(f => f is not null)
            .OrderBy(f => f.Code).ThenBy(f => f.Target, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal)
            .ToArray();
        Errors = all.Where(f => f.Severity == SchemaPackageValidationSeverity.Error).ToArray();
        Warnings = all.Where(f => f.Severity == SchemaPackageValidationSeverity.Warning).ToArray();
    }

    public IReadOnlyList<SchemaPackageValidationError> Errors { get; }
    public IReadOnlyList<SchemaPackageValidationError> Warnings { get; }

    public bool Equals(SchemaPackageValidationResult? other) =>
        other is not null && SequenceEquality.Equal(Errors, other.Errors) && SequenceEquality.Equal(Warnings, other.Warnings);

    public override int GetHashCode() => HashCode.Combine(SequenceEquality.Hash(Errors), SequenceEquality.Hash(Warnings));

    [JsonIgnore] public bool IsValid => Errors.Count == 0;
    [JsonIgnore] public int ErrorCount => Errors.Count;

    [JsonIgnore]
    public string ValidationSummary => IsValid
        ? $"Valid ({Warnings.Count} warning(s))."
        : $"Invalid: {Errors.Count} error(s), {Warnings.Count} warning(s). First: {Errors[0].Code}.";
}
