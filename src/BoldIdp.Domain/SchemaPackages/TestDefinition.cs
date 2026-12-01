using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>
/// Expected outcomes for a sample document, carried with the package (tests/*, FR-7G).
/// Contract only: nothing is executed, classified, extracted or compared.
/// </summary>
public sealed record TestDefinition
{
    /// <summary>Upper bound for <see cref="ExpectedJson"/>, so binary or document payloads are not embedded.</summary>
    public const int MaxExpectedJsonLength = 64 * 1024;

    private const int MaxSampleFileLength = 255;
    private const int MaxNameLength = 100;
    private const int MaxDescriptionLength = 500;
    private const int MaxTagCount = 20;

    [JsonConstructor]
    public TestDefinition(
        string sampleFile,
        string expectedClassification,
        string expectedSchema,
        IReadOnlyList<string>? expectedFields,
        string? expectedJson,
        string? id = null,
        string? name = null,
        string? description = null,
        double? expectedConfidence = null,
        IReadOnlyList<string>? tags = null,
        bool enabled = true)
    {
        ValidateSampleFile(sampleFile);
        if (string.IsNullOrWhiteSpace(expectedClassification))
            throw new ArgumentException("Expected classification is required.", nameof(expectedClassification));
        if (string.IsNullOrWhiteSpace(expectedSchema))
            throw new ArgumentException("Expected schema is required.", nameof(expectedSchema));
        expectedFields ??= Array.Empty<string>();
        if (expectedFields.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Expected fields must not contain blank names.", nameof(expectedFields));
        ValidateExpectedJson(expectedJson);

        var normalizedId = string.IsNullOrWhiteSpace(id) ? sampleFile.Trim() : id.Trim();
        if (normalizedId.Length == 0)
            throw new ArgumentException("Test case id is required.", nameof(id));

        var normalizedName = string.IsNullOrWhiteSpace(name) ? normalizedId : name.Trim();
        if (normalizedName.Length > MaxNameLength)
            throw new ArgumentException($"Test case name is limited to {MaxNameLength} characters.", nameof(name));

        var normalizedDescription = description?.Trim() ?? string.Empty;
        if (normalizedDescription.Length > MaxDescriptionLength)
            throw new ArgumentException($"Test case description is limited to {MaxDescriptionLength} characters.", nameof(description));

        if (expectedConfidence is < 0 or > 1)
            throw new ArgumentException("Expected confidence must be between 0.0 and 1.0.", nameof(expectedConfidence));

        var normalizedTags = tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (normalizedTags.Length > MaxTagCount)
            throw new ArgumentException($"Tags are limited to {MaxTagCount} items.", nameof(tags));

        SampleFile = sampleFile.Trim();
        ExpectedClassification = expectedClassification.Trim();
        ExpectedSchema = expectedSchema.Trim();
        ExpectedFields = expectedFields.Select(x => x.Trim()).ToArray();
        ExpectedJson = expectedJson;
        Id = normalizedId;
        Name = normalizedName;
        Description = normalizedDescription;
        ExpectedConfidence = expectedConfidence;
        Tags = normalizedTags;
        Enabled = enabled;
    }

    /// <summary>Reference name of the sample file only. Never a path and never file content.</summary>
    public string SampleFile { get; }

    /// <summary>Expected document type; must equal the package document type (see <see cref="TestDefinitionChecks"/>).</summary>
    public string ExpectedClassification { get; }

    /// <summary>Expected schema name; must equal the package schema name.</summary>
    public string ExpectedSchema { get; }

    /// <summary>Names of schema fields expected in the output; each must exist in the schema.</summary>
    public IReadOnlyList<string> ExpectedFields { get; }

    /// <summary>Optional expected structured output as well-formed JSON text.</summary>
    public string? ExpectedJson { get; }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public double? ExpectedConfidence { get; }
    public IReadOnlyList<string> Tags { get; }
    public bool Enabled { get; }

    public bool Equals(TestDefinition? other) =>
        other is not null
        && SampleFile == other.SampleFile && ExpectedClassification == other.ExpectedClassification
        && ExpectedSchema == other.ExpectedSchema && ExpectedJson == other.ExpectedJson
        && Id == other.Id && Name == other.Name && Description == other.Description
        && ExpectedConfidence == other.ExpectedConfidence && Enabled == other.Enabled
        && SequenceEquality.Equal(ExpectedFields, other.ExpectedFields)
        && SequenceEquality.Equal(Tags, other.Tags);

    public override int GetHashCode() => HashCode.Combine(
        HashCode.Combine(SampleFile, ExpectedClassification, ExpectedSchema, ExpectedJson, Id),
        HashCode.Combine(Name, Description, ExpectedConfidence, Enabled),
        HashCode.Combine(SequenceEquality.Hash(ExpectedFields), SequenceEquality.Hash(Tags)));

    private static void ValidateSampleFile(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Sample file reference is required.", nameof(value));
        if (value.Length > MaxSampleFileLength
            || value.Contains('/') || value.Contains('\\') || value.Contains("..", StringComparison.Ordinal)
            || value.Any(char.IsControl)
            || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Sample file must be a plain file name reference, not a path or embedded content.", nameof(value));
    }

    private static void ValidateExpectedJson(string? json)
    {
        if (json is null) return;
        if (json.Length > MaxExpectedJsonLength)
            throw new ArgumentException("Expected JSON is too large.", nameof(json));
        try { using var _ = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException ex) { throw new ArgumentException("Expected JSON must be well-formed.", nameof(json), ex); }
    }
}

/// <summary>Pure structural checks for <see cref="TestDefinition"/> against its package (FR-7G). Returns errors; never throws for invalid content.</summary>
public static class TestDefinitionChecks
{
    public static IReadOnlyList<string> CheckReferences(TestDefinition test, SchemaPackage package)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(package);
        var errors = new List<string>();

        if (!string.Equals(test.ExpectedClassification, package.DocumentType, StringComparison.OrdinalIgnoreCase))
            errors.Add($"Expected classification '{test.ExpectedClassification}' does not match package document type '{package.DocumentType}'.");
        if (!string.Equals(test.ExpectedSchema, package.SchemaName, StringComparison.OrdinalIgnoreCase))
            errors.Add($"Expected schema '{test.ExpectedSchema}' does not match package schema '{package.SchemaName}'.");

        var names = package.Schema.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        errors.AddRange(test.ExpectedFields.Where(f => !names.Contains(f)).Select(f => $"Expected field not in schema: {f}"));
        return errors;
    }
}
