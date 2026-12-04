namespace BoldIdp.Application.Integrations;

using System.Globalization;
using System.Text.Json;

/// <summary>One mapping rule of a REST or SFTP destination: the outbound name, the value format, and whether the field is left out.</summary>
public sealed record FieldMappingRule(string? Name, string? Format, bool Exclude);

/// <summary>
/// Field mapping for destinations that send the schema-shaped payload (REST API and SFTP).
/// The destination's "fieldMappings" setting holds one rule set per document schema, keyed by dotted schema path:
/// <c>invoiceNumber</c>, a group <c>Payment</c> and its member <c>Payment.dueDate</c>, a table <c>LineItems</c> and its column
/// <c>LineItems.amount</c>. Array rows add no path segment. A field with no rule is sent unchanged, so a destination without
/// mappings sends exactly the stored payload.
/// </summary>
public static class PayloadFieldMapper
{
    public const string ConfigKey = "fieldMappings";

    /// <summary>The rules for one schema (matched ignoring case and punctuation); empty when the destination has none for it.</summary>
    public static IReadOnlyDictionary<string, FieldMappingRule> Resolve(IReadOnlyDictionary<string, string> config, string? schemaName)
    {
        var empty = new Dictionary<string, FieldMappingRule>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(schemaName) || !config.TryGetValue(ConfigKey, out var raw) || string.IsNullOrWhiteSpace(raw)) return empty;

        Dictionary<string, Dictionary<string, FieldMappingRule>>? all;
        try { all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, FieldMappingRule>>>(raw, JsonSerializerOptions.Web); }
        catch (JsonException) { return empty; }
        if (all is null) return empty;

        var hit = all.FirstOrDefault(m => Normalize(m.Key) == Normalize(schemaName));
        if (hit.Value is null) return empty;
        var rules = new Dictionary<string, FieldMappingRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, rule) in hit.Value)
        {
            if (rule is not null) rules[path] = rule;
        }

        return rules;
    }

    /// <summary>Renames, formats and drops fields of the payload by the rules, keeping its nesting.</summary>
    public static Dictionary<string, object?> Apply(IReadOnlyDictionary<string, object?> payload, IReadOnlyDictionary<string, FieldMappingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(rules);
        return MapObject(payload, string.Empty, rules);
    }

    private static Dictionary<string, object?> MapObject(IReadOnlyDictionary<string, object?> obj, string prefix, IReadOnlyDictionary<string, FieldMappingRule> rules)
    {
        var result = new Dictionary<string, object?>();
        foreach (var (key, value) in obj)
        {
            var path = prefix.Length == 0 ? key : $"{prefix}.{key}";
            rules.TryGetValue(path, out var rule);
            if (rule?.Exclude == true) continue;

            var name = string.IsNullOrWhiteSpace(rule?.Name) ? key : rule!.Name!.Trim();
            // Names are checked when the destination is saved; a clash that slips through keeps both values.
            var target = name;
            for (var i = 2; result.ContainsKey(target); i++) target = $"{name}_{i}";
            result[target] = MapValue(value, path, rule?.Format, rules);
        }

        return result;
    }

    private static object? MapValue(object? value, string path, string? format, IReadOnlyDictionary<string, FieldMappingRule> rules) => value switch
    {
        IReadOnlyDictionary<string, object?> obj => MapObject(obj, path, rules),
        string text => Format(text, format),
        IEnumerable<object?> list => list.Select(item => MapValue(item, path, format, rules)).ToList(),
        _ => Format(value, format),
    };

    private static object? Format(object? value, string? format)
    {
        if (value is null || string.IsNullOrWhiteSpace(format)) return value;
        var formatted = FieldFormatter.Apply(value, format);
        return formatted is null ? null : Convert.ToString(formatted, CultureInfo.InvariantCulture);
    }

    private static string Normalize(string name) => System.Text.RegularExpressions.Regex.Replace(name, "[^A-Za-z0-9]", string.Empty).ToLowerInvariant();
}
