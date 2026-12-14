using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>
/// A keyword term with an optional weight (FR-7E). Matching convention for future consumers:
/// case-insensitive whole word/phrase. Generic terms are weak signals. Contract only; nothing is matched here.
/// </summary>
public sealed record KeywordDefinition
{
    [JsonConstructor]
    public KeywordDefinition(string term, double? weight = null)
    {
        if (string.IsNullOrWhiteSpace(term))
            throw new ArgumentException("Keyword term is required.", nameof(term));
        if (weight is { } w && (double.IsNaN(w) || w < 0.0 || w > 1.0))
            throw new ArgumentOutOfRangeException(nameof(weight), "Weight must be between 0.0 and 1.0.");
        Term = term;
        Weight = weight;
    }

    public string Term { get; }
    public double? Weight { get; }
}

/// <summary>A named confidence weighting/boost rule (FR-7E). Contract only; never evaluated here.</summary>
public sealed record ConfidenceRuleDefinition
{
    [JsonConstructor]
    public ConfidenceRuleDefinition(string name, double weight)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Rule name is required.", nameof(name));
        if (double.IsNaN(weight) || weight < -1.0 || weight > 1.0)
            throw new ArgumentOutOfRangeException(nameof(weight), "Weight must be between -1.0 and 1.0.");
        Name = name;
        Weight = weight;
    }

    public string Name { get; }
    public double Weight { get; }
}

/// <summary>
/// LLM escalation settings (FR-7E). Disabled by default. <see cref="Provider"/> is an opaque string;
/// no provider is called. When enabled, a provider name is required.
/// </summary>
public sealed record LlmEscalationDefinition
{
    public static LlmEscalationDefinition Disabled { get; } = new(false, 0.0, null);

    [JsonConstructor]
    public LlmEscalationDefinition(bool enabled, double threshold, string? provider)
    {
        ClassifierDefinition.RequireThreshold(threshold, nameof(threshold));
        if (enabled && string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException("Provider is required when LLM escalation is enabled.", nameof(provider));
        Enabled = enabled;
        Threshold = threshold;
        Provider = provider;
    }

    public bool Enabled { get; }
    public double Threshold { get; }
    public string? Provider { get; }
}

/// <summary>Importance of a schema field when classifying (Schema Designer: High, Medium, Low).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClassificationWeight>))]
public enum ClassificationWeight
{
    Low = 0,
    Medium = 1,
    High = 2
}

/// <summary>Marks one schema field as a classification signal. The field must exist in the schema (checked by <see cref="ClassifierDefinitionChecks.CheckSchemaReferences"/>).</summary>
public sealed record ClassificationFieldDefinition
{
    [JsonConstructor]
    public ClassificationFieldDefinition(string fieldName, bool enabled = true, ClassificationWeight weight = ClassificationWeight.Medium)
    {
        if (string.IsNullOrWhiteSpace(fieldName))
            throw new ArgumentException("Classification field name is required.", nameof(fieldName));
        if (!Enum.IsDefined(weight))
            throw new ArgumentOutOfRangeException(nameof(weight), "Weight must be High, Medium or Low.");
        FieldName = fieldName.Trim();
        Enabled = enabled;
        Weight = weight;
    }

    public string FieldName { get; }
    public bool Enabled { get; }
    public ClassificationWeight Weight { get; }

    /// <summary>Score contribution used by the engine when the field was extracted with a value.</summary>
    public double Contribution => Weight switch { ClassificationWeight.High => 0.3, ClassificationWeight.Medium => 0.2, _ => 0.1 };
}

/// <summary>Classifier configuration asset owned by a package (classifier.json, FR-7E). Contract only.</summary>
public sealed record ClassifierDefinition
{
    [JsonConstructor]
    public ClassifierDefinition(
        IReadOnlyList<KeywordDefinition>? keywords,
        IReadOnlyList<string>? regexPatterns,
        IReadOnlyList<string>? examplePhrases,
        double threshold,
        IReadOnlyList<ConfidenceRuleDefinition>? confidenceRules,
        LlmEscalationDefinition? llmEscalation,
        int? minimumMatchScore = null,
        bool autoAssignSchema = true,
        IReadOnlyList<ClassificationFieldDefinition>? classificationFields = null,
        bool neverSendToAi = false)
    {
        if (minimumMatchScore is { } score)
        {
            if (score < 0 || score > 100)
                throw new ArgumentOutOfRangeException(nameof(minimumMatchScore), "Minimum match score must be between 0 and 100.");
            // The 0-100 score and the 0.0-1.0 threshold are one setting; an explicit, different score wins.
            if (score != (int)Math.Round(threshold * 100, MidpointRounding.AwayFromZero)) threshold = score / 100.0;
        }
        RequireThreshold(threshold, nameof(threshold));
        AutoAssignSchema = autoAssignSchema;
        NeverSendToAi = neverSendToAi;
        ClassificationFields = Copy(classificationFields, nameof(classificationFields));
        Keywords = Copy(keywords, nameof(keywords));
        RegexPatterns = Copy(regexPatterns, nameof(regexPatterns));
        ExamplePhrases = Copy(examplePhrases, nameof(examplePhrases));
        ConfidenceRules = Copy(confidenceRules, nameof(confidenceRules));
        Threshold = threshold;
        LlmEscalation = llmEscalation ?? LlmEscalationDefinition.Disabled;
    }

    public IReadOnlyList<KeywordDefinition> Keywords { get; }
    public IReadOnlyList<string> RegexPatterns { get; }
    public IReadOnlyList<string> ExamplePhrases { get; }

    /// <summary>Minimum confidence for the package's document type to win (0.0-1.0, D7).</summary>
    public double Threshold { get; }

    public IReadOnlyList<ConfidenceRuleDefinition> ConfidenceRules { get; }
    public LlmEscalationDefinition LlmEscalation { get; }

    /// <summary>The threshold as the 0-100 percentage the Schema Designer shows (70 for 0.70).</summary>
    public int? MinimumMatchScore => (int)Math.Round(Threshold * 100, MidpointRounding.AwayFromZero);

    /// <summary>When false the document type is still detected, but the schema is not assigned automatically.</summary>
    public bool AutoAssignSchema { get; }

    /// <summary>Schema fields used as classification signals, with an enabled flag and a High/Medium/Low weight.</summary>
    public IReadOnlyList<ClassificationFieldDefinition> ClassificationFields { get; }

    /// <summary>
    /// Documents of this type are never sent to AI (requirements FR-7): not for extraction, and the type is left out of AI classification.
    /// Written to classifier.json only when true, so existing packages are unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeverSendToAi { get; }

    /// <summary>Copies the designer-level settings of <paramref name="source"/> onto this classifier (used when a keyword, pattern or rule edit rebuilds the classifier).</summary>
    public ClassifierDefinition CarrySettings(ClassifierDefinition source) =>
        new(Keywords, RegexPatterns, ExamplePhrases, Threshold, ConfidenceRules, LlmEscalation, null, source.AutoAssignSchema, source.ClassificationFields, source.NeverSendToAi);

    public bool Equals(ClassifierDefinition? other) =>
        other is not null
        && Threshold == other.Threshold
        && AutoAssignSchema == other.AutoAssignSchema
        && NeverSendToAi == other.NeverSendToAi
        && SequenceEquality.Equal(ClassificationFields, other.ClassificationFields)
        && LlmEscalation == other.LlmEscalation
        && SequenceEquality.Equal(Keywords, other.Keywords)
        && SequenceEquality.Equal(RegexPatterns, other.RegexPatterns)
        && SequenceEquality.Equal(ExamplePhrases, other.ExamplePhrases)
        && SequenceEquality.Equal(ConfidenceRules, other.ConfidenceRules);

    public override int GetHashCode() => HashCode.Combine(
        HashCode.Combine(Threshold, AutoAssignSchema, NeverSendToAi, SequenceEquality.Hash(ClassificationFields)),
        LlmEscalation, SequenceEquality.Hash(Keywords), SequenceEquality.Hash(RegexPatterns),
        SequenceEquality.Hash(ExamplePhrases), SequenceEquality.Hash(ConfidenceRules));

    internal static void RequireThreshold(double value, string name)
    {
        if (double.IsNaN(value) || value < 0.0 || value > 1.0)
            throw new ArgumentOutOfRangeException(name, "Threshold must be between 0.0 and 1.0.");
    }

    private static T[] Copy<T>(IReadOnlyList<T>? items, string name)
    {
        if (items is null) return Array.Empty<T>();
        if (items.Any(i => i is null))
            throw new ArgumentException("Collection must not contain null.", name);
        return items.ToArray();
    }
}

/// <summary>Pure helpers for classifier configuration (FR-7E, D7). No classification is performed.</summary>
public static class ClassifierDefinitionChecks
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>Effective threshold = max(package threshold, global floor).</summary>
    public static double EffectiveThreshold(double packageThreshold, double globalFloor)
    {
        ClassifierDefinition.RequireThreshold(packageThreshold, nameof(packageThreshold));
        ClassifierDefinition.RequireThreshold(globalFloor, nameof(globalFloor));
        return Math.Max(packageThreshold, globalFloor);
    }

    /// <summary>Every classification field must name a schema field (case-insensitive) and appear once.</summary>
    public static IReadOnlyList<string> CheckSchemaReferences(ClassifierDefinition classifier, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(schema);
        var names = new HashSet<string>(schema.Fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        var errors = classifier.ClassificationFields
            .Where(f => !names.Contains(f.FieldName))
            .Select(f => $"Unknown schema field in classifier: {f.FieldName}")
            .ToList();
        errors.AddRange(classifier.ClassificationFields.GroupBy(f => f.FieldName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => $"Duplicate classification field: {g.Key}"));
        return errors;
    }

    /// <summary>Reported when a classifier has nothing to match on.</summary>
    public const string NoSignalMessage = "Classifier must define at least one keyword, regex pattern, or confidence rule.";

    /// <summary>Returns errors for regex patterns that are blank or do not compile. Never throws for invalid content.</summary>
    public static IReadOnlyList<string> Check(ClassifierDefinition classifier)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        var errors = new List<string>();
        if (classifier.Keywords.Count == 0 && classifier.RegexPatterns.Count == 0 && classifier.ConfidenceRules.Count == 0 && classifier.ClassificationFields.Count == 0)
            errors.Add(NoSignalMessage);

        foreach (var pattern in classifier.RegexPatterns)
        {
            try { _ = new Regex(pattern, RegexOptions.None, RegexTimeout); }
            catch (ArgumentException) { errors.Add($"Invalid regex pattern: {pattern}"); }
        }

        foreach (var g in classifier.Keywords.GroupBy(k => k.Term, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate keyword: {g.Key}");
        foreach (var g in classifier.RegexPatterns.GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Count() > 1))
            errors.Add($"Duplicate regex pattern: {g.Key}");
        foreach (var g in classifier.ExamplePhrases.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate example phrase: {g.Key}");

        foreach (var g in classifier.ConfidenceRules.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate confidence rule name: {g.Key}");

        return errors;
    }
}
