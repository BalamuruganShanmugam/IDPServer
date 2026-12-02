using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>One extracted field as the engine sees it. <see cref="Confidence"/> is on the internal 0-1 scale.</summary>
public sealed record ValidationFieldInput(string FieldName, string? Value, decimal Confidence);

/// <summary>
/// A failed rule. <see cref="Code"/> is the rule type (for example "pattern") or "minimumConfidence". With a schema (FR-7D.6),
/// <see cref="SchemaPath"/> is the failing field's schema path and <see cref="RowIndex"/> its 1-based row in a table, list or
/// repeating group, so the review screen marks exactly that cell.
/// </summary>
public sealed record ValidationViolation(string FieldName, string RuleId, string Code, ValidationSeverity Severity, string Message, string? SchemaPath = null, int? RowIndex = null);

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

    /// <summary>
    /// Rules against the schema, as ABBYY runs them (FR-7D.6): a rule names a schema field by path; a rule on a table column, list or
    /// repeating-group member runs once per row; "required" on a column checks every existing row; "columnSum" compares a column's
    /// total with a single field. Fields are placed by <see cref="BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure"/>.
    /// A rule whose field is not in the schema is matched by extracted name, as without a schema.
    /// </summary>
    public static IReadOnlyList<ValidationViolation> Evaluate(IReadOnlyList<ValidationRuleDefinition> rules, IReadOnlyCollection<ValidationFieldInput> fields, SchemaDefinition? schema)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(fields);
        if (schema is null) return Evaluate(rules, fields);

        var inputs = fields.ToList();
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(inputs.Select(f => f.FieldName).ToList(), schema);
        // REQ-1: only the best value of a single-value field is checked; the other candidates play no part.
        var losers = BoldIdp.Application.Reviews.Workspace.BestValue.Losers(
            inputs.Select(f => new BoldIdp.Application.Reviews.Workspace.BestValue.Candidate(f.Value, f.Confidence, null)).ToList(), placements, schema);
        var byPath = new Dictionary<string, List<(ValidationFieldInput Input, int? Row)>>(StringComparer.Ordinal);
        for (var i = 0; i < inputs.Count; i++)
        {
            if (losers.Contains(i) || placements[i].SchemaPath is not { } path) continue;
            var key = Key(path);
            if (!byPath.TryGetValue(key, out var list)) byPath[key] = list = [];
            list.Add((inputs[i], placements[i].RowIndex));
        }

        var leaves = RepeatingByPath(schema);
        string? Resolve(string name) =>
            leaves.Keys.FirstOrDefault(p => Key(p) == Key(name))
            ?? leaves.Keys.FirstOrDefault(p => !p.Contains('.') && Key(p) == Key(name));

        var violations = new List<ValidationViolation>();
        var unmatched = new List<ValidationRuleDefinition>();
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            var path = Resolve(rule.FieldName);
            if (path is null)
            {
                unmatched.Add(rule);
                continue;
            }

            var entries = byPath.TryGetValue(Key(path), out var found) ? found.OrderBy(e => e.Row ?? 0).ToList() : [];
            if (rule.RuleType == ValidationRuleType.ColumnSum)
            {
                violations.AddRange(CheckColumnSum(rule, path, entries, byPath, Resolve));
            }
            else if (leaves[path])
            {
                // ABBYY: a rule on a column runs for each row that exists; an empty table has no rows to check.
                foreach (var (input, row) in entries) Check(rule, input, path, row, violations);
            }
            else
            {
                var first = entries.FirstOrDefault();
                Check(rule, first.Input, path, null, violations);
            }
        }

        if (unmatched.Count > 0) violations.AddRange(Evaluate(unmatched, fields));
        return violations;
    }

    // Leaf paths of the schema, true when the field repeats (a table column, a multiple-items field, a repeating-group member).
    private static Dictionary<string, bool> RepeatingByPath(SchemaDefinition schema)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Walk(IReadOnlyList<FieldDefinition> fields, string? parent, bool repeating)
        {
            foreach (var f in fields)
            {
                var path = parent is null ? f.Name : $"{parent}.{f.Name}";
                if (f.DataType == FieldDataType.Table) foreach (var c in f.Children) result[$"{path}.{c.Name}"] = true;
                else if (f.DataType == FieldDataType.Object) Walk(f.Children, path, repeating || f.MultipleItems);
                else result[path] = repeating || f.MultipleItems || f.DataType == FieldDataType.Array;
            }
        }

        Walk(schema.Fields, null, false);
        return result;
    }

    private static void Check(ValidationRuleDefinition rule, ValidationFieldInput? field, string path, int? row, List<ValidationViolation> into)
    {
        var name = field?.FieldName ?? rule.FieldName;
        var label = row is null ? path : $"{path} (row {row})";
        var value = field?.Value;
        if (rule.RuleType == ValidationRuleType.Required && string.IsNullOrWhiteSpace(value))
        {
            into.Add(Violation(rule, name, "required", $"{label} is required.") with { SchemaPath = path, RowIndex = row });
            return;
        }

        if (string.IsNullOrWhiteSpace(value) || field is null) return;
        var failure = CheckType(rule, value);
        if (failure is not null) into.Add(Violation(rule, name, failure.Value.Code, failure.Value.Message) with { SchemaPath = path, RowIndex = row });
        if (rule.MinimumConfidence is { } min && field.Confidence * 100m < min)
            into.Add(Violation(rule, name, "minimumConfidence", $"{label} confidence is below the minimum of {min}.") with { SchemaPath = path, RowIndex = row });
    }

    // ABBYY column total: the column's numbers added up must equal the total field, within the tolerance.
    private static IEnumerable<ValidationViolation> CheckColumnSum(ValidationRuleDefinition rule, string columnPath, List<(ValidationFieldInput Input, int? Row)> cells,
        Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath, Func<string, string?> resolve)
    {
        if (!TryString(rule.Parameters, "totalField", out var totalName) || resolve(totalName) is not { } totalPath) yield break;
        var tolerance = TryDecimal(rule.Parameters, "tolerance", out var t) ? t : 0.01m;
        var sum = 0m;
        foreach (var (input, row) in cells)
        {
            if (string.IsNullOrWhiteSpace(input.Value)) continue;
            if (TryNumber(input.Value, out var n)) sum += n;
            else yield return Violation(rule, input.FieldName, "number", $"{columnPath} (row {row}) must be a number to be added up.") with { SchemaPath = columnPath, RowIndex = row };
        }

        var total = byPath.TryGetValue(Key(totalPath), out var totals) ? totals.FirstOrDefault().Input : null;
        var totalLabel = total?.FieldName ?? totalPath;
        if (total is null || string.IsNullOrWhiteSpace(total.Value) || !TryNumber(total.Value, out var expected))
        {
            yield return Violation(rule, totalLabel, "columnSum", $"{totalPath} must be a number to compare with the {columnPath} total of {sum}.") with { SchemaPath = totalPath };
            yield break;
        }

        if (Math.Abs(sum - expected) > tolerance)
            yield return Violation(rule, totalLabel, "columnSum", $"The {columnPath} column adds up to {sum}, but {totalPath} is {expected}.") with { SchemaPath = totalPath };
    }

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
