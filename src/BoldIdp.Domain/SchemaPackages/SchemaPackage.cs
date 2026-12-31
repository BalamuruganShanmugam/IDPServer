namespace BoldIdp.Domain.SchemaPackages;

/// <summary>
/// Aggregate root: logical schema package (FR-7B). A configuration contract only; no runtime behaviour.
/// </summary>
public sealed class SchemaPackage : IEquatable<SchemaPackage>
{
    private readonly List<MappingDefinition> _mappings;
    private readonly List<TestDefinition> _tests;
    private readonly List<ValidationRuleDefinition> _validationRules;
    private readonly List<TestAssetFileDefinition> _testAssetFiles;

    public SchemaPackage(
        PackageMetadata metadata,
        string documentType,
        string schemaName,
        SchemaDefinition schema,
        ClassifierDefinition classifier,
        SchemaDocumentation documentation,
        IEnumerable<MappingDefinition>? mappings = null,
        IEnumerable<TestDefinition>? tests = null,
        IEnumerable<ValidationRuleDefinition>? validationRules = null,
        IEnumerable<TestAssetFileDefinition>? testAssetFiles = null,
        ReviewSettingsDefinition? reviewSettings = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(documentation);

        ReviewSettings = reviewSettings ?? ReviewSettingsDefinition.Default;
        Metadata = metadata;
        DocumentType = documentType;
        SchemaName = schemaName;
        Schema = schema;
        Classifier = classifier;
        Documentation = documentation;
        _mappings = (mappings ?? []).ToList();
        _tests = (tests ?? []).ToList();
        _validationRules = (validationRules ?? []).ToList();
        _testAssetFiles = (testAssetFiles ?? []).ToList();
        if (_mappings.Contains(null!) || _tests.Contains(null!) || _validationRules.Contains(null!) || _testAssetFiles.Contains(null!))
            throw new ArgumentException("Mappings, tests, validation rules and test asset files must not contain null entries.");
    }

    // Binds JSON properties (IReadOnlyList) that the public IEnumerable-based constructor cannot. Private, so the public API is unchanged.
    [System.Text.Json.Serialization.JsonConstructor]
    private SchemaPackage(
        PackageMetadata metadata,
        string documentType,
        string schemaName,
        SchemaDefinition schema,
        ClassifierDefinition classifier,
        SchemaDocumentation documentation,
        IReadOnlyList<MappingDefinition> mappings,
        IReadOnlyList<TestDefinition> tests,
        IReadOnlyList<ValidationRuleDefinition>? validationRules = null,
        IReadOnlyList<TestAssetFileDefinition>? testAssetFiles = null,
        ReviewSettingsDefinition? reviewSettings = null)
        : this(metadata, documentType, schemaName, schema, classifier, documentation, (IEnumerable<MappingDefinition>?)mappings, (IEnumerable<TestDefinition>?)tests, (IEnumerable<ValidationRuleDefinition>?)validationRules, (IEnumerable<TestAssetFileDefinition>?)testAssetFiles, reviewSettings)
    {
    }

    public PackageMetadata Metadata { get; }
    public string DocumentType { get; }
    public string SchemaName { get; }
    public SchemaDefinition Schema { get; }
    public ClassifierDefinition Classifier { get; }
    public SchemaDocumentation Documentation { get; }
    public IReadOnlyList<MappingDefinition> Mappings => _mappings.AsReadOnly();
    public IReadOnlyList<TestDefinition> Tests => _tests.AsReadOnly();
    public IReadOnlyList<ValidationRuleDefinition> ValidationRules => _validationRules.AsReadOnly();
    public IReadOnlyList<TestAssetFileDefinition> TestAssetFiles => _testAssetFiles.AsReadOnly();

    /// <summary>Manual-review behaviour tied to the validation rules; all flags false for packages that never set it.</summary>
    public ReviewSettingsDefinition ReviewSettings { get; }

    /// <summary>The same package with a different schema (for example the same fields with permanent ids filled in).</summary>
    public SchemaPackage WithSchema(SchemaDefinition schema) =>
        new(Metadata, DocumentType, SchemaName, schema, Classifier, Documentation, Mappings, Tests, ValidationRules, TestAssetFiles, ReviewSettings);

    /// <summary>The same package with different review settings.</summary>
    public SchemaPackage WithReviewSettings(ReviewSettingsDefinition? settings) =>
        new(Metadata, DocumentType, SchemaName, Schema, Classifier, Documentation, Mappings, Tests, ValidationRules, TestAssetFiles, settings);

    public PackageId PackageId => Metadata.PackageId;
    public SchemaVersion SchemaVersion => Metadata.SchemaVersion;
    public SchemaSource SchemaSource => Metadata.Source;
    public PackageVersion PackageVersion => Metadata.PackageVersion;
    public DateTimeOffset CreatedDate => Metadata.CreatedDate;
    public DateTimeOffset UpdatedDate => Metadata.UpdatedDate;
    public bool Enabled => Metadata.Enabled;

    /// <summary>Lossless projection to the persisted schema metadata (FR-7A).</summary>
    public SchemaMetadata ToSchemaMetadata() => new(SchemaName, SchemaVersion, SchemaSource);

    /// <summary>Value equality over all contents (serialization round-trip checks). It does not redefine aggregate identity.</summary>
    public bool Equals(SchemaPackage? other) =>
        other is not null
        && Metadata == other.Metadata && DocumentType == other.DocumentType && SchemaName == other.SchemaName
        && Schema == other.Schema && Classifier == other.Classifier && Documentation == other.Documentation
        && SequenceEquality.Equal(Mappings, other.Mappings) && SequenceEquality.Equal(Tests, other.Tests)
        && SequenceEquality.Equal(ValidationRules, other.ValidationRules)
        && SequenceEquality.Equal(TestAssetFiles, other.TestAssetFiles)
        && ReviewSettings == other.ReviewSettings;

    public override bool Equals(object? obj) => obj is SchemaPackage other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        Metadata, DocumentType, SchemaName, Schema, Classifier, Documentation,
        HashCode.Combine(SequenceEquality.Hash(Mappings), SequenceEquality.Hash(Tests), SequenceEquality.Hash(ValidationRules), SequenceEquality.Hash(TestAssetFiles)));
}
