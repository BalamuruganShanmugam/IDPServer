using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>A validation rule as the client sends it: one entry per field and validation type.</summary>
/// <summary>One client validation row. <c>FieldName</c> is a schema path (FR-7D.6); <c>TotalField</c> on a table column adds an ABBYY column-total rule.</summary>
public sealed record ClientValidationRuleDto(string? FieldName, bool? Required, string? ValidationType, string? Rule, int? MinimumConfidence, string? TotalField = null);

/// <summary>Client validation contract: <c>{ "rules": [], "reviewSettings": {} }</c>. A missing part is left unchanged on save.</summary>
public sealed record ClientValidationDto(IReadOnlyList<ClientValidationRuleDto>? Rules, ReviewSettingsDefinition? ReviewSettings);

/// <summary>
/// Translation between the client validation contract and the stored <see cref="ValidationRuleDefinition"/> model. Stored packages
/// keep their format. Rules the client cannot express (crossField, custom, disabled) are preserved on save and hidden on read.
/// Rule strings: Regex = the pattern; Number and Length = "min,max" (either side may be empty); Date = a format or empty;
/// List = comma-separated values; None = empty.
/// </summary>
public static class ClientValidationTranslator
{
    public static readonly string[] ValidationTypes = ["None", "Regex", "Number", "Date", "Length", "List"];

    public static ClientValidationDto ToClient(IReadOnlyList<ValidationRuleDefinition> stored, ReviewSettingsDefinition reviewSettings)
    {
        var entries = new List<ClientValidationRuleDto>();
        foreach (var group in stored.Where(IsClientRule).GroupBy(r => r.FieldName, StringComparer.OrdinalIgnoreCase))
        {
            var rules = group.ToList();
            var required = rules.Any(r => r.RuleType == ValidationRuleType.Required);
            var confidence = rules.Select(r => r.MinimumConfidence).FirstOrDefault(c => c is not null);
            var typed = new List<(string Type, string Rule)>();

            foreach (var r in rules.Where(r => r.RuleType == ValidationRuleType.Pattern)) typed.Add(("Regex", Str(r, "pattern")));
            foreach (var r in rules.Where(r => r.RuleType == ValidationRuleType.Date)) typed.Add(("Date", Str(r, "format")));
            foreach (var r in rules.Where(r => r.RuleType == ValidationRuleType.List))
                typed.Add(("List", string.Join(",", r.Parameters.TryGetValue("values", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.GetString() ?? string.Empty) : [])));
            if (rules.Any(r => r.RuleType is ValidationRuleType.MinLength or ValidationRuleType.MaxLength))
                typed.Add(("Length", Bounds(rules, ValidationRuleType.MinLength, ValidationRuleType.MaxLength, null)));
            if (rules.Any(r => r.RuleType is ValidationRuleType.MinValue or ValidationRuleType.MaxValue or ValidationRuleType.Range || IsKind(r, ValidationRuleEngine.NumberKind)))
                typed.Add(("Number", Bounds(rules, ValidationRuleType.MinValue, ValidationRuleType.MaxValue, ValidationRuleType.Range)));

            if (typed.Count == 0) typed.Add(("None", string.Empty));
            var name = rules[0].FieldName;
            var total = rules.Where(r => r.RuleType == ValidationRuleType.ColumnSum).Select(r => Str(r, "totalField")).FirstOrDefault(t => t.Length > 0);
            for (var i = 0; i < typed.Count; i++)
                entries.Add(new ClientValidationRuleDto(name, i == 0 ? required : false, typed[i].Type, typed[i].Rule, i == 0 ? confidence : null, i == 0 ? total : null));
        }

        return new ClientValidationDto(entries, reviewSettings);
    }

    /// <summary>Builds the stored rules for a client save. Throws <see cref="ArgumentException"/> (reported as 422) listing every problem.</summary>
    public static IReadOnlyList<ValidationRuleDefinition> ToStored(
        IReadOnlyList<ClientValidationRuleDto> client, IReadOnlyList<ValidationRuleDefinition> existing, SchemaDefinition schema)
    {
        var errors = new List<string>();
        // FR-7D.6: rows name any schema field by path, table columns and group members included.
        var fields = SchemaFieldStructure.Flatten(schema.Fields).GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Field, StringComparer.OrdinalIgnoreCase);
        var result = existing.Where(r => !IsClientRule(r)).ToList();
        var ids = new HashSet<string>(result.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        var perField = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in client)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.FieldName)) { errors.Add("Each rule needs a fieldName."); continue; }
            if (!fields.TryGetValue(entry.FieldName.Trim(), out var field)) { errors.Add($"Rule references unknown field '{entry.FieldName}'."); continue; }
            var path = fields.Keys.First(k => string.Equals(k, entry.FieldName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (entry.MinimumConfidence is < 0 or > 100) { errors.Add($"Field '{field.Name}' minimumConfidence must be between 0 and 100."); continue; }

            var type = ValidationTypes.FirstOrDefault(t => string.Equals(t, string.IsNullOrWhiteSpace(entry.ValidationType) ? "None" : entry.ValidationType.Trim(), StringComparison.OrdinalIgnoreCase));
            if (type is null) { errors.Add($"Field '{field.Name}' has an unsupported validationType '{entry.ValidationType}'. Use {string.Join(", ", ValidationTypes)}."); continue; }

            // minimumConfidence is stored once per field, on its first generated rule, so a violation is never reported twice.
            var confidence = perField.Add(path) ? entry.MinimumConfidence : null;
            var produced = new List<(ValidationRuleType Type, Dictionary<string, JsonElement> Parameters)>();
            if (entry.Required == true) produced.Add((ValidationRuleType.Required, []));

            var text = entry.Rule?.Trim() ?? string.Empty;
            switch (type)
            {
                case "Regex":
                    if (text.Length == 0) { errors.Add($"Field '{field.Name}' needs a rule (the regular expression) for validationType Regex."); break; }
                    try { _ = new Regex(text, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                    catch (ArgumentException) { errors.Add($"Field '{field.Name}' has an invalid regular expression."); break; }
                    produced.Add((ValidationRuleType.Pattern, new() { ["pattern"] = Json(text) }));
                    break;
                case "Date":
                    if (text.Length > 0) produced.Add((ValidationRuleType.Date, new() { ["format"] = Json(text) }));
                    else produced.Add((ValidationRuleType.Date, []));
                    break;
                case "List":
                    var values = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (values.Length == 0) { errors.Add($"Field '{field.Name}' needs a comma-separated rule for validationType List."); break; }
                    produced.Add((ValidationRuleType.List, new() { ["values"] = JsonSerializer.SerializeToElement(values) }));
                    break;
                case "Length":
                    AddBounds(produced, text, field.Name, integer: true, ValidationRuleType.MinLength, ValidationRuleType.MaxLength, null, errors);
                    break;
                case "Number":
                    AddBounds(produced, text, field.Name, integer: false, ValidationRuleType.MinValue, ValidationRuleType.MaxValue, ValidationRuleType.Range, errors);
                    break;
            }

            if (!string.IsNullOrWhiteSpace(entry.TotalField))
                produced.Add((ValidationRuleType.ColumnSum, new() { ["totalField"] = Json(entry.TotalField.Trim()), ["tolerance"] = JsonSerializer.SerializeToElement(0.01m) }));

            if (produced.Count == 0 && confidence is not null)
                produced.Add((ValidationRuleType.Custom, new() { [ValidationRuleEngine.KindParameter] = Json(ValidationRuleEngine.ConfidenceKind) }));

            for (var i = 0; i < produced.Count; i++)
            {
                var (ruleType, parameters) = produced[i];
                var id = UniqueId(path.Replace('.', '_'), ruleType, ids);
                try
                {
                    var rule = new ValidationRuleDefinition(id, $"{field.DisplayName} {ruleType}", null, path, ruleType, parameters, null, true, ValidationSeverity.Error, i == 0 ? confidence : null);
                    errors.AddRange(ValidationRuleDefinitionChecks.Check(rule, schema.Fields));
                    result.Add(rule);
                }
                catch (ArgumentException ex) { errors.Add(ex.Message); }
            }
        }

        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors.Distinct()));
        return result;
    }

    // Client rules are the ones it can express: enabled, and a type the engine and the translator both know.
    private static bool IsClientRule(ValidationRuleDefinition r) =>
        r.Enabled && r.RuleType switch
        {
            ValidationRuleType.CrossField => false,
            ValidationRuleType.Custom => IsKind(r, ValidationRuleEngine.NumberKind) || IsKind(r, ValidationRuleEngine.ConfidenceKind),
            _ => true
        };

    private static bool IsKind(ValidationRuleDefinition r, string kind) =>
        r.RuleType == ValidationRuleType.Custom && r.Parameters.TryGetValue(ValidationRuleEngine.KindParameter, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == kind;

    private static string Str(ValidationRuleDefinition r, string key) =>
        r.Parameters.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static string Bounds(List<ValidationRuleDefinition> rules, ValidationRuleType minType, ValidationRuleType maxType, ValidationRuleType? rangeType)
    {
        string min = string.Empty, max = string.Empty;
        foreach (var r in rules)
        {
            if (r.RuleType == minType) min = Num(r, "value");
            else if (r.RuleType == maxType) max = Num(r, "value");
            else if (rangeType is not null && r.RuleType == rangeType) { min = Num(r, "min"); max = Num(r, "max"); }
        }

        return min.Length == 0 && max.Length == 0 ? string.Empty : $"{min},{max}";
    }

    private static string Num(ValidationRuleDefinition r, string key) =>
        r.Parameters.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static void AddBounds(List<(ValidationRuleType, Dictionary<string, JsonElement>)> produced, string text, string field, bool integer,
        ValidationRuleType minType, ValidationRuleType maxType, ValidationRuleType? rangeType, List<string> errors)
    {
        if (text.Length == 0)
        {
            if (rangeType is not null) produced.Add((ValidationRuleType.Custom, new() { [ValidationRuleEngine.KindParameter] = Json(ValidationRuleEngine.NumberKind) }));
            else errors.Add($"Field '{field}' needs a rule such as \"min,max\" for validationType Length.");
            return;
        }

        var parts = text.Split(',');
        if (parts.Length > 2) { errors.Add($"Field '{field}' rule must be \"min,max\"."); return; }
        decimal? min = null, max = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0) continue;
            if (!decimal.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || (integer && (n < 0 || n != decimal.Truncate(n))))
            { errors.Add($"Field '{field}' rule has an invalid {(integer ? "length" : "number")} '{part}'."); return; }
            if (i == 0) min = n; else max = n;
        }

        if (parts.Length == 1) max = null;
        if (min is null && max is null) { errors.Add($"Field '{field}' rule needs at least a minimum or a maximum."); return; }
        if (min is not null && max is not null && min > max) { errors.Add($"Field '{field}' rule minimum must not exceed the maximum."); return; }

        if (min is not null && max is not null && rangeType is { } range)
            produced.Add((range, new() { ["min"] = JsonSerializer.SerializeToElement(min.Value), ["max"] = JsonSerializer.SerializeToElement(max.Value) }));
        else
        {
            if (min is not null) produced.Add((minType, new() { ["value"] = JsonSerializer.SerializeToElement(min.Value) }));
            if (max is not null) produced.Add((maxType, new() { ["value"] = JsonSerializer.SerializeToElement(max.Value) }));
        }
    }

    private static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value);

    private static string UniqueId(string field, ValidationRuleType type, HashSet<string> taken)
    {
        var stem = "r-" + Regex.Replace(field, "[^A-Za-z0-9]+", string.Empty, RegexOptions.None, TimeSpan.FromMilliseconds(100));
        if (stem.Length > 70) stem = stem[..70];
        var id = $"{stem}-{type}".ToLowerInvariant();
        for (var n = 2; !taken.Add(id); n++) id = $"{stem}-{type}-{n}".ToLowerInvariant();
        return id;
    }
}

/// <summary>Saves the client validation contract; the stored rule model is unchanged.</summary>
public sealed record ClientValidationArtifactChange(ClientValidationDto Validation) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ArgumentNullException.ThrowIfNull(Validation);
        var rules = Validation.Rules is null ? p.ValidationRules : ClientValidationTranslator.ToStored(Validation.Rules, p.ValidationRules, p.Schema);
        var review = Validation.ReviewSettings ?? p.ReviewSettings;
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, rules, p.TestAssetFiles, review);
    }
}
