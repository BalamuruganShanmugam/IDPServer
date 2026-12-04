using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Pure self-consistency checks for a <see cref="SchemaDefinition"/> (FR-7D). Returns errors; never throws for invalid content.</summary>
public static class SchemaDefinitionChecks
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static IReadOnlyList<string> Check(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var errors = new List<string>();

        foreach (var g in schema.Fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate field name: {g.Key}");

        foreach (var g in schema.Fields.GroupBy(f => f.DisplayOrder).Where(g => g.Count() > 1))
            errors.Add($"Duplicate display order: {g.Key}");

        foreach (var f in Flatten(schema.Fields))
            if (f.ConfidenceThreshold is { } ct && (ct < 50 || ct > 100))
                errors.Add($"Confidence threshold for {f.Name} must be between 50 and 100.");

        errors.AddRange(SchemaFieldStructure.Check(schema));
        errors.AddRange(SchemaRuleChecks.Check(schema));
        return errors;
    }

    private static IEnumerable<FieldDefinition> Flatten(IReadOnlyList<FieldDefinition> fields)
    {
        foreach (var f in fields)
        {
            yield return f;
            foreach (var c in Flatten(f.Children)) yield return c;
        }
    }
}
