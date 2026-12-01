using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>One extracted field as the engine sees it. <see cref="Confidence"/> is on the internal 0-1 scale.</summary>
public sealed record ValidationFieldInput(string FieldName, string? Value, decimal Confidence);

/// <summary>A failed rule. <see cref="Code"/> is the rule type (for example "pattern") or "minimumConfidence".</summary>
public sealed record ValidationViolation(string FieldName, string RuleId, string Code, ValidationSeverity Severity, string Message);

/// <summary>
/// Runs stored <see cref="ValidationRuleDefinition"/> rules against extracted fields: required, pattern (regex), number
/// (min/max/range), date, length, list and minimum confidence. Pure: no I/O, no clock, no shared state.
/// Rules the engine does not execute (crossField and custom rules other than the number/confidence markers) are skipped.
/// </summary>
public static class ValidationRuleEngine
{
    /// <summary>Marker used by the client translation layer for an unbounded Number rule and for a confidence-only rule.</summary>
    public const string KindParameter = "kind";
    public const string NumberKind = "number";
    public const string ConfidenceKind = "confidence";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static IReadOnlyList<ValidationViolation> Evaluate(IReadOnlyList<ValidationRuleDefinition> rules, IReadOnlyCollection<ValidationFieldInput> fields)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(fields);

        var byKey = new Dictionary<string, ValidationFieldInput>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var key = Key(field.FieldName);
            if (key.Length > 0) byKey.TryAdd(key, field);
        }

        var violations = new List<ValidationViolation>();
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            byKey.TryGetValue(Key(rule.FieldName), out var field);
            var name = field?.FieldName ?? rule.FieldName;
            var value = field?.Value;
            var hasValue = !string.IsNullOrWhiteSpace(value);

            if (rule.RuleType == ValidationRuleType.Required && !hasValue)
            {
                violations.Add(Violation(rule, name, "required", $"{name} is required."));
                continue;
            }

            // Nothing to check on an absent value; "required" is the rule that reports absence.
            if (!hasValue || field is null) continue;

            var failure = CheckType(rule, value!);
            if (failure is not null) violations.Add(Violation(rule, name, failure.Value.Code, failure.Value.Message));

            if (rule.MinimumConfidence is { } min && field.Confidence * 100m < min)
                violations.Add(Violation(rule, name, "minimumConfidence", $"{name} confidence is below the minimum of {min}."));
        }

        return violations;
    }

    private static (string Code, string Message)? CheckType(ValidationRuleDefinition rule, string value)
    {
        var p = rule.Parameters;
        var name = rule.FieldName;
        switch (rule.RuleType)
        {
            case ValidationRuleType.Pattern:
                if (!TryString(p, "pattern", out var pattern)) return null;
                try
                {
                    return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, RegexTimeout) ? null : ("pattern", $"{name} does not match the required pattern.");
                }
                catch (RegexMatchTimeoutException)
                {
                    return ("pattern", $"{name} could not be checked against the required pattern.");
                }

            case ValidationRuleType.MinLength:
                return TryDecimal(p, "value", out var minLength) && value.Length < minLength ? ("minLength", $"{name} must be at least {minLength:0} characters.") : null;

            case ValidationRuleType.MaxLength:
                return TryDecimal(p, "value", out var maxLength) && value.Length > maxLength ? ("maxLength", $"{name} must be at most {maxLength:0} characters.") : null;

            case ValidationRuleType.MinValue:
                if (!TryNumber(value, out var n1)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "value", out var minValue) && n1 < minValue ? ("minValue", $"{name} must be at least {minValue}.") : null;

            case ValidationRuleType.MaxValue:
                if (!TryNumber(value, out var n2)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "value", out var maxValue) && n2 > maxValue ? ("maxValue", $"{name} must be at most {maxValue}.") : null;

            case ValidationRuleType.Range:
                if (!TryNumber(value, out var n3)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "min", out var lo) && TryDecimal(p, "max", out var hi) && (n3 < lo || n3 > hi)
                    ? ("range", $"{name} must be between {lo} and {hi}.")
                    : null;

            case ValidationRuleType.Date:
                var format = TryString(p, "format", out var f) ? f : null;
                var ok = format is null
                    ? DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    : DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
                return ok ? null : ("date", format is null ? $"{name} must be a valid date." : $"{name} must be a valid date in the format {format}.");

            case ValidationRuleType.List:
                if (!p.TryGetValue("values", out var values) || values.ValueKind != JsonValueKind.Array) return null;
                var allowed = values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Trim());
                return allowed.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase) ? null : ("list", $"{name} must be one of the allowed values.");

            case ValidationRuleType.Custom:
                return TryString(p, KindParameter, out var kind) && kind == NumberKind && !TryNumber(value, out _)
                    ? ("number", $"{name} must be a number.")
                    : null;

            default:
                return null;
        }
    }

    private static ValidationViolation Violation(ValidationRuleDefinition rule, string fieldName, string code, string defaultMessage) =>
        new(fieldName, rule.Id, code, rule.Severity, string.IsNullOrWhiteSpace(rule.ErrorMessage) ? defaultMessage : rule.ErrorMessage!);

    // Names match regardless of spaces, case and punctuation ("Invoice Number" == InvoiceNumber), the same way classification matches fields.
    internal static string Key(string? name) => Regex.Replace(name ?? string.Empty, @"[^\p{L}\p{N}]+", string.Empty, RegexOptions.None, RegexTimeout).ToLowerInvariant();

    internal static bool TryNumber(string value, out decimal number) =>
        decimal.TryParse(Regex.Replace(value, @"[\p{Sc}\s]", string.Empty, RegexOptions.None, RegexTimeout), NumberStyles.Number, CultureInfo.InvariantCulture, out number);

    private static bool TryString(IReadOnlyDictionary<string, JsonElement> p, string key, out string value)
    {
        value = string.Empty;
        if (!p.TryGetValue(key, out var e) || e.ValueKind != JsonValueKind.String) return false;
        value = e.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryDecimal(IReadOnlyDictionary<string, JsonElement> p, string key, out decimal value)
    {
        value = 0;
        return p.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out value);
    }
}
