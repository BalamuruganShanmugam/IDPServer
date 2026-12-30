using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Pure self-consistency checks for a <see cref="SchemaDefinition"/> (FR-7D). Returns errors; never throws for invalid content.</summary>
public static class SchemaDefinitionChecks
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static IReadOnlyList<string> Check(SchemaDefinition schema)
    {
        var errors = new List<string>(CheckNamesAndThresholds(schema));

        foreach (var g in schema.Fields.GroupBy(f => f.DisplayOrder).Where(g => g.Count() > 1))
            errors.Add($"Duplicate display order: {g.Key}");

        errors.AddRange(SchemaFieldStructure.Check(schema));
        errors.AddRange(SchemaRuleChecks.Check(schema));
        return errors;
    }

    /// <summary>Checks every save enforces: top-level names are unique (nested ones: <see cref="SchemaFieldStructure"/>) and thresholds are possible.</summary>
    public static IReadOnlyList<string> CheckNamesAndThresholds(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var errors = schema.Fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => $"Duplicate field name: {g.Key}").ToList();
        errors.AddRange(Flatten(schema.Fields).Where(f => f.ConfidenceThreshold is < 50 or > 100)
            .Select(f => $"Confidence threshold for {f.Name} must be between 50 and 100."));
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
