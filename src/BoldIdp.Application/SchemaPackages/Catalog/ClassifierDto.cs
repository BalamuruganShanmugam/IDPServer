using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages.Catalog;

public sealed record KeywordDto(string? Term, double? Weight);

public sealed record ConfidenceRuleDto(string? Name, double? Weight);

public sealed record LlmEscalationDto(bool Enabled, double Threshold, string? Provider);

/// <summary>Weight is "High", "Medium" or "Low" (case-insensitive); anything else is reported as a validation error.</summary>
public sealed record ClassificationFieldDto(string? FieldName, bool? Enabled, string? Weight);

/// <summary>
/// Strongly typed classifier.json payload (S-005R-08R). It is lenient on purpose: bad content is reported as a list of
/// validation errors (HTTP 422) by <see cref="ClassifierDtoMapper"/> instead of surfacing as an exception (HTTP 500).
/// A missing property is read as its default: empty list, threshold 0.5, escalation disabled.
/// </summary>
public sealed record ClassifierDto(
    IReadOnlyList<KeywordDto?>? Keywords,
    IReadOnlyList<string?>? RegexPatterns,
    IReadOnlyList<string?>? ExamplePhrases,
    double? Threshold,
    IReadOnlyList<ConfidenceRuleDto?>? ConfidenceRules,
    LlmEscalationDto? LlmEscalation,
    int? MinimumMatchScore = null,
    bool? AutoAssignSchema = null,
    IReadOnlyList<ClassificationFieldDto?>? ClassificationFields = null,
    bool? NeverSendToAi = null);

public static class ClassifierDtoMapper
{
    public const int MaxTextLength = 500;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>Builds the domain classifier, or returns every reason it is invalid. Never throws for bad content.</summary>
    public static (ClassifierDefinition? Classifier, IReadOnlyList<string> Errors) ToDefinition(ClassifierDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var errors = new List<string>();

        var keywords = new List<KeywordDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in dto.Keywords ?? [])
        {
            if (k is null || string.IsNullOrWhiteSpace(k.Term)) { errors.Add("Keywords must not be null or empty."); continue; }
            var term = k.Term.Trim();
            if (term.Length > MaxTextLength) { errors.Add($"Keyword '{term[..40]}...' exceeds {MaxTextLength} characters."); continue; }
            if (k.Weight is { } w && (double.IsNaN(w) || w < 0.0 || w > 1.0)) { errors.Add($"Keyword '{term}' weight must be between 0.0 and 1.0."); continue; }
            if (!seen.Add(term)) { errors.Add($"Duplicate keyword: {term}"); continue; }
            keywords.Add(new KeywordDefinition(term, k.Weight));
        }

        var patterns = Texts(dto.RegexPatterns, "Regex pattern", errors, caseSensitive: true);
        foreach (var pattern in patterns)
        {
            try { _ = new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout); }
            catch (ArgumentException) { errors.Add($"Invalid regex pattern: {pattern}"); }
        }

        var phrases = Texts(dto.ExamplePhrases, "Example phrase", errors, caseSensitive: false);

        // MinimumMatchScore (0-100) is the Schema Designer's name for the threshold; when both are sent the score wins.
        if (dto.MinimumMatchScore is < 0 or > 100) errors.Add("Minimum match score must be between 0 and 100.");
        var threshold = dto.MinimumMatchScore is { } score and >= 0 and <= 100 ? score / 100.0 : dto.Threshold ?? 0.5;

        var fields = new List<ClassificationFieldDefinition>();
        var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in dto.ClassificationFields ?? [])
        {
            if (f is null || string.IsNullOrWhiteSpace(f.FieldName)) { errors.Add("Classification fields need a field name."); continue; }
            var fieldName = f.FieldName.Trim();
            if (!Enum.TryParse<ClassificationWeight>(f.Weight ?? nameof(ClassificationWeight.Medium), true, out var weight) || !Enum.IsDefined(weight))
            { errors.Add($"Classification field '{fieldName}' weight must be High, Medium or Low."); continue; }
            if (!fieldNames.Add(fieldName)) { errors.Add($"Duplicate classification field: {fieldName}"); continue; }
            fields.Add(new ClassificationFieldDefinition(fieldName, f.Enabled ?? true, weight));
        }
        if (double.IsNaN(threshold) || threshold < 0.0 || threshold > 1.0) errors.Add("Threshold must be between 0.0 and 1.0.");

        var rules = new List<ConfidenceRuleDefinition>();
        var ruleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in dto.ConfidenceRules ?? [])
        {
            if (r is null || string.IsNullOrWhiteSpace(r.Name) || r.Weight is null) { errors.Add("Confidence rules need a name and a weight."); continue; }
            var name = r.Name.Trim();
            if (double.IsNaN(r.Weight.Value) || r.Weight < -1.0 || r.Weight > 1.0) { errors.Add($"Confidence rule '{name}' weight must be between -1.0 and 1.0."); continue; }
            if (!ruleNames.Add(name)) { errors.Add($"Duplicate confidence rule name: {name}"); continue; }
            rules.Add(new ConfidenceRuleDefinition(name, r.Weight.Value));
        }

        var llm = dto.LlmEscalation ?? new LlmEscalationDto(false, 0.0, null);
        errors.AddRange(LlmEscalationRules.Check(llm.Enabled, llm.Threshold, llm.Provider));

        if (errors.Count > 0) return (null, errors);
        return (new ClassifierDefinition(keywords, patterns, phrases, threshold, rules,
            new LlmEscalationDefinition(llm.Enabled, llm.Threshold, string.IsNullOrWhiteSpace(llm.Provider) ? null : llm.Provider.Trim()),
            null, dto.AutoAssignSchema ?? true, fields, dto.NeverSendToAi ?? false), []);
    }

    private static List<string> Texts(IReadOnlyList<string?>? items, string label, List<string> errors, bool caseSensitive)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var item in items ?? [])
        {
            if (string.IsNullOrWhiteSpace(item)) { errors.Add($"{label}s must not be null or empty."); continue; }
            var text = caseSensitive ? item : item.Trim();
            if (text.Length > MaxTextLength) { errors.Add($"{label} exceeds {MaxTextLength} characters."); continue; }
            if (!seen.Add(text)) { errors.Add($"Duplicate {label.ToLowerInvariant()}: {text}"); continue; }
            result.Add(text);
        }
        return result;
    }
}

/// <summary>LLM escalation rules shared by the DTO path and the whole-package check.</summary>
public static class LlmEscalationRules
{
    private static readonly Regex ProviderName = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // No provider registry exists yet, so "supported" means a well-formed provider name. Tighten here when one is added.
    public static IReadOnlyList<string> Check(bool enabled, double threshold, string? provider)
    {
        var errors = new List<string>();
        if (double.IsNaN(threshold) || threshold < 0.0 || threshold > 1.0)
            errors.Add("LLM escalation threshold must be between 0.0 and 1.0.");
        if (enabled && string.IsNullOrWhiteSpace(provider))
            errors.Add("LLM escalation provider is required when escalation is enabled.");
        else if (!string.IsNullOrWhiteSpace(provider) && !ProviderName.IsMatch(provider.Trim()))
            errors.Add($"LLM escalation provider '{provider}' is not supported.");
        return errors;
    }
}
