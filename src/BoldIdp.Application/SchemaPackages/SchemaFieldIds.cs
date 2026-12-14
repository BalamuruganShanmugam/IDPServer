using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// Gives every schema field a permanent id. Fields that already have one keep it; a field without one (saved before ids existed, or
/// new in the editor) gets a new one; a repeated id (a copied field) is replaced on the later copy. Pure.
/// </summary>
public static class SchemaFieldIds
{
    public static SchemaDefinition Ensure(SchemaDefinition schema, Func<string>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var next = newId ?? (() => Guid.NewGuid().ToString("N"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fields = Walk(schema.Fields, seen, next, out var changed);
        return changed ? new SchemaDefinition(schema.SchemaName, schema.DocumentType, fields, schema.Rules) : schema;
    }

    /// <summary>True when every field, at every level, has an id.</summary>
    public static bool AllHaveIds(SchemaDefinition schema) => All(schema.Fields);

    private static IReadOnlyList<FieldDefinition> Walk(IReadOnlyList<FieldDefinition> fields, HashSet<string> seen, Func<string> next, out bool changed)
    {
        changed = false;
        var result = new List<FieldDefinition>(fields.Count);
        foreach (var field in fields)
        {
            var id = field.Id;
            if (id is null || !seen.Add(id))
            {
                id = next();
                seen.Add(id);
            }

            var children = Walk(field.Children, seen, next, out var childrenChanged);
            if (id == field.Id && !childrenChanged)
            {
                result.Add(field);
                continue;
            }

            changed = true;
            result.Add(new FieldDefinition(field.Name, field.DataType, field.Required, field.Hints, field.DisplayOrder, field.DisplayName, children, field.ConfidenceThreshold, id) { Sensitive = field.Sensitive });
        }

        return result;
    }

    private static bool All(IReadOnlyList<FieldDefinition> fields) => fields.All(f => f.Id is not null && All(f.Children));
}
