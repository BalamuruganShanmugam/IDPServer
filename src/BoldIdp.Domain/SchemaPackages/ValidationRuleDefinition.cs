using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

[JsonConverter(typeof(JsonStringEnumConverter<ValidationRuleType>))]
public enum ValidationRuleType
{
    [JsonStringEnumMemberName("required")] Required = 0,
    [JsonStringEnumMemberName("minLength")] MinLength = 1,
    [JsonStringEnumMemberName("maxLength")] MaxLength = 2,
    [JsonStringEnumMemberName("pattern")] Pattern = 3,
    [JsonStringEnumMemberName("minValue")] MinValue = 4,
    [JsonStringEnumMemberName("maxValue")] MaxValue = 5,
    [JsonStringEnumMemberName("range")] Range = 6,
    [JsonStringEnumMemberName("custom")] Custom = 7,
    [JsonStringEnumMemberName("crossField")] CrossField = 8,
    [JsonStringEnumMemberName("date")] Date = 9,
    [JsonStringEnumMemberName("list")] List = 10,
    /// <summary>
    /// ABBYY column total (FR-7D.6): the values of a table column (the rule's field, such as "LineItems.Amount") must add up to the
    /// field named by parameter "totalField" (such as "SubtotalAmount"), within parameter "tolerance" (default 0.01).
    /// </summary>
    [JsonStringEnumMemberName("columnSum")] ColumnSum = 11
}

[JsonConverter(typeof(JsonStringEnumConverter<ValidationSeverity>))]
public enum ValidationSeverity
{
    [JsonStringEnumMemberName("error")] Error = 0,
    [JsonStringEnumMemberName("warning")] Warning = 1,
    [JsonStringEnumMemberName("info")] Info = 2
}

public sealed record ValidationRuleDefinition
{
    [JsonConstructor]
    public ValidationRuleDefinition(
        string id,
        string name,
        string? description,
        string fieldName,
        ValidationRuleType ruleType,
        IReadOnlyDictionary<string, JsonElement>? parameters,
        string? errorMessage,
        bool enabled = true,
        ValidationSeverity severity = ValidationSeverity.Error,
        int? minimumConfidence = null)
    {
        if (minimumConfidence is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(minimumConfidence), "Minimum confidence must be between 0 and 100.");
        MinimumConfidence = minimumConfidence;
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Validation rule id is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Validation rule name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(fieldName))
            throw new ArgumentException("Validation rule fieldName is required.", nameof(fieldName));
        if (!Enum.IsDefined(ruleType))
            throw new ArgumentOutOfRangeException(nameof(ruleType), "Unsupported validation rule type.");
        if (!Enum.IsDefined(severity))
            throw new ArgumentOutOfRangeException(nameof(severity), "Unsupported validation severity.");

        Id = id;
        Name = name;
        Description = description;
        FieldName = fieldName;
        RuleType = ruleType;
        Parameters = parameters is null ? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, JsonElement>(parameters, StringComparer.OrdinalIgnoreCase);
        ErrorMessage = errorMessage;
        Enabled = enabled;
        Severity = severity;
    }

    public string Id { get; }
    public string Name { get; }
    public string? Description { get; }
    public string FieldName { get; }
    public ValidationRuleType RuleType { get; }
    public IReadOnlyDictionary<string, JsonElement> Parameters { get; }
    public string? ErrorMessage { get; }
    public bool Enabled { get; }
    public ValidationSeverity Severity { get; }

    /// <summary>Extracted values with a lower confidence (0-100) fail this rule's field; null means no confidence requirement.</summary>
    public int? MinimumConfidence { get; }
}

/// <summary>Package-level review behaviour that goes with the validation rules (Schema Designer "reviewSettings").</summary>
public sealed record ReviewSettingsDefinition(bool RequireManualReview = false, bool HighlightFailedFields = false, bool BlockExportOnValidationFailure = false)
{
    /// <summary>What a stored schema means that never saved these settings. Not the start value of a new schema: see <see cref="ForNewSchema"/>.</summary>
    public static ReviewSettingsDefinition Default { get; } = new();

    /// <summary>The settings of a schema that is new, imported, duplicated or reset: every document is reviewed until a person switches it off.</summary>
    public static ReviewSettingsDefinition ForNewSchema(ReviewSettingsDefinition? source = null) => (source ?? Default) with { RequireManualReview = true };
}

public static class ValidationRuleDefinitionChecks
{
    private static readonly Regex RuleIdRegex = new("^[A-Za-z][A-Za-z0-9_-]{0,99}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly string[] AllowedOperators = ["==", "!=", ">", ">=", "<", "<="];

    public static IReadOnlyList<string> Check(ValidationRuleDefinition rule, IReadOnlyList<FieldDefinition> fields)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(fields);

        var errors = new List<string>();
        // FR-7D.6: a rule can target any schema field by its dotted path, table columns and group members included.
        var fieldNames = SchemaFieldStructure.Flatten(fields).Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!RuleIdRegex.IsMatch(rule.Id))
            errors.Add($"Validation rule id '{rule.Id}' is invalid.");

        if (rule.Name.Length > 100)
            errors.Add($"Validation rule '{rule.Id}' name exceeds 100 characters.");

        if (rule.Description is not null && rule.Description.Length > 500)
            errors.Add($"Validation rule '{rule.Id}' description exceeds 500 characters.");

        if (rule.ErrorMessage is not null && rule.ErrorMessage.Length > 500)
            errors.Add($"Validation rule '{rule.Id}' error message exceeds 500 characters.");

        if (!fieldNames.Contains(rule.FieldName))
            errors.Add($"Validation rule '{rule.Id}' references unknown field '{rule.FieldName}'.");

        errors.AddRange(CheckParameters(rule, fieldNames, fields));
        return errors;
    }

    private static IReadOnlyList<string> CheckParameters(ValidationRuleDefinition rule, HashSet<string> fieldNames, IReadOnlyList<FieldDefinition> fields)
    {
        return rule.RuleType switch
        {
            ValidationRuleType.Required => [],
            ValidationRuleType.MinLength => CheckNonNegativeInteger(rule, "value"),
            ValidationRuleType.MaxLength => CheckNonNegativeInteger(rule, "value"),
            ValidationRuleType.Pattern => CheckPattern(rule),
            ValidationRuleType.MinValue => CheckNumber(rule, "value"),
            ValidationRuleType.MaxValue => CheckNumber(rule, "value"),
            ValidationRuleType.Range => CheckRange(rule),
            ValidationRuleType.CrossField => CheckCrossField(rule, fieldNames),
            ValidationRuleType.Custom => [],
            ValidationRuleType.Date => [],
            ValidationRuleType.List => CheckList(rule),
            ValidationRuleType.ColumnSum => CheckColumnSum(rule, fields),
            _ => [$"Validation rule '{rule.Id}' has unsupported type '{rule.RuleType}'."]
        };
    }

    private static IReadOnlyList<string> CheckNonNegativeInteger(ValidationRuleDefinition rule, string key)
    {
        if (!TryGetInt(rule.Parameters, key, out var value) || value < 0)
            return [$"Validation rule '{rule.Id}' requires a non-negative integer parameter '{key}'."];
        return [];
    }

    private static IReadOnlyList<string> CheckPattern(ValidationRuleDefinition rule)
    {
        if (!TryGetString(rule.Parameters, "pattern", out var pattern) || string.IsNullOrWhiteSpace(pattern))
            return [$"Validation rule '{rule.Id}' requires a string parameter 'pattern'."];

        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return [];
        }
        catch (ArgumentException)
        {
            return [$"Validation rule '{rule.Id}' pattern is not a valid regex."];
        }
    }

    // The rule's field must be a table column and "totalField" a single-value field outside tables.
    private static IReadOnlyList<string> CheckColumnSum(ValidationRuleDefinition rule, IReadOnlyList<FieldDefinition> fields)
    {
        var errors = new List<string>();
        var all = SchemaFieldStructure.Flatten(fields).ToList();
        var tables = all.Where(x => x.Field.DataType == FieldDataType.Table).ToList();
        if (!tables.Any(t => t.Field.Children.Any(c => string.Equals($"{t.Path}.{c.Name}", rule.FieldName, StringComparison.OrdinalIgnoreCase))))
            errors.Add($"Validation rule '{rule.Id}' must target a table column, such as 'LineItems.Amount'.");

        if (!TryGetString(rule.Parameters, "totalField", out var total) || string.IsNullOrWhiteSpace(total))
            errors.Add($"Validation rule '{rule.Id}' requires parameter 'totalField'.");
        else if (!SingleValuePaths(fields, null).Contains(total, StringComparer.OrdinalIgnoreCase))
            errors.Add($"Validation rule '{rule.Id}' total field '{total}' must be a single-value field outside tables.");

        if (rule.Parameters.ContainsKey("tolerance") && !(TryGetDecimal(rule.Parameters, "tolerance", out var tolerance) && tolerance >= 0))
            errors.Add($"Validation rule '{rule.Id}' tolerance must be a number of zero or more.");
        return errors;
    }

    private static IEnumerable<string> SingleValuePaths(IReadOnlyList<FieldDefinition> fields, string? parent)
    {
        foreach (var f in fields)
        {
            var path = parent is null ? f.Name : $"{parent}.{f.Name}";
            if (f.DataType == FieldDataType.Object)
                foreach (var nested in SingleValuePaths(f.Children, path)) yield return nested;
            else if (f.DataType is not (FieldDataType.Table or FieldDataType.Object))
                yield return path;
        }
    }

    private static IReadOnlyList<string> CheckList(ValidationRuleDefinition rule)
    {
        if (!rule.Parameters.TryGetValue("values", out var values) || values.ValueKind != JsonValueKind.Array
            || values.GetArrayLength() == 0 || values.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String))
            return [$"Validation rule '{rule.Id}' requires a non-empty string array parameter 'values'."];
        return [];
    }

    private static IReadOnlyList<string> CheckNumber(ValidationRuleDefinition rule, string key)
    {
        if (!TryGetDecimal(rule.Parameters, key, out _))
            return [$"Validation rule '{rule.Id}' requires a numeric parameter '{key}'."];
        return [];
    }

    private static IReadOnlyList<string> CheckRange(ValidationRuleDefinition rule)
    {
        if (!TryGetDecimal(rule.Parameters, "min", out var min) || !TryGetDecimal(rule.Parameters, "max", out var max))
            return [$"Validation rule '{rule.Id}' requires numeric parameters 'min' and 'max'."];
        if (min > max)
            return [$"Validation rule '{rule.Id}' requires min <= max."];
        return [];
    }

    private static IReadOnlyList<string> CheckCrossField(ValidationRuleDefinition rule, HashSet<string> fieldNames)
    {
        var errors = new List<string>();
        if (!TryGetString(rule.Parameters, "dependentFieldName", out var dependentFieldName) || string.IsNullOrWhiteSpace(dependentFieldName))
            errors.Add($"Validation rule '{rule.Id}' requires parameter 'dependentFieldName'.");
        else if (!fieldNames.Contains(dependentFieldName))
            errors.Add($"Validation rule '{rule.Id}' references unknown dependent field '{dependentFieldName}'.");

        if (!TryGetString(rule.Parameters, "operator", out var op) || !AllowedOperators.Contains(op, StringComparer.Ordinal))
            errors.Add($"Validation rule '{rule.Id}' requires parameter 'operator' with a supported comparison operator.");

        return errors;
    }

    private static bool TryGetString(IReadOnlyDictionary<string, JsonElement> parameters, string key, out string value)
    {
        value = string.Empty;
        if (!parameters.TryGetValue(key, out var element) || element.ValueKind != JsonValueKind.String)
            return false;

        value = element.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryGetInt(IReadOnlyDictionary<string, JsonElement> parameters, string key, out int value)
    {
        value = 0;
        if (!parameters.TryGetValue(key, out var element)) return false;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }

    private static bool TryGetDecimal(IReadOnlyDictionary<string, JsonElement> parameters, string key, out decimal value)
    {
        value = 0;
        if (!parameters.TryGetValue(key, out var element)) return false;
        return element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value);
    }
}

/// <summary>
/// validation.json. Written as <c>{ "rules": [], "reviewSettings": {} }</c>. For backward compatibility a plain array of rules
/// (the earlier format) is still read, with default review settings.
/// </summary>
public sealed record ValidationArtifactDefinition(IReadOnlyList<ValidationRuleDefinition> Rules, ReviewSettingsDefinition ReviewSettings)
{
    public static ValidationArtifactDefinition Parse(JsonElement root, JsonSerializerOptions options)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return new(root.Deserialize<IReadOnlyList<ValidationRuleDefinition>>(options) ?? [], ReviewSettingsDefinition.Default);
        if (root.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Validation must be an array of rules or an object with rules and reviewSettings.");

        var rules = root.TryGetProperty("rules", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.Deserialize<IReadOnlyList<ValidationRuleDefinition>>(options) ?? []
            : [];
        var review = root.TryGetProperty("reviewSettings", out var s) && s.ValueKind == JsonValueKind.Object
            ? s.Deserialize<ReviewSettingsDefinition>(options) ?? ReviewSettingsDefinition.Default
            : ReviewSettingsDefinition.Default;
        return new(rules, review);
    }
}
