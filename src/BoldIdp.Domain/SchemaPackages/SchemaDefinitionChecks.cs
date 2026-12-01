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

        foreach (var f in schema.Fields.Where(f => f.Pattern is not null))
        {
            try { _ = new Regex(f.Pattern!, RegexOptions.None, RegexTimeout); }
            catch (ArgumentException) { errors.Add($"Invalid pattern for field: {f.Name}"); }
        }

        errors.AddRange(SchemaFieldStructure.Check(schema));
        errors.AddRange(SchemaRuleChecks.Check(schema));
        return errors;
    }
}
