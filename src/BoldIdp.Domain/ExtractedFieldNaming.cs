namespace BoldIdp.Domain;

/// <summary>
/// Deterministic handling of repeated field names (IDP-EX-006). Every extracted field is kept in <see cref="ExtractionResult.DetailedFields"/>, in
/// the order the document gave them. The flat name-to-value map that older consumers read cannot hold two values under one name, so repeats get a
/// numbered suffix: the first keeps its name, the next is "Name (2)", then "Name (3)". The same input always gives the same keys, and no value is lost.
/// </summary>
public static class ExtractedFieldNaming
{
    /// <summary>Key for the n-th (1-based) occurrence of a name: the plain name for the first, "Name (n)" after.</summary>
    public static string KeyFor(string name, int occurrence) => occurrence <= 1 ? name : $"{name} ({occurrence})";

    public static IReadOnlyDictionary<string, string> ToFieldMap(IEnumerable<ExtractedField> fields)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            seen[field.Name] = seen.TryGetValue(field.Name, out var count) ? count + 1 : 1;
            map[KeyFor(field.Name, seen[field.Name])] = field.Value;
        }

        return map;
    }

    /// <summary>Same numbering for persisted fields, in stored order.</summary>
    public static IReadOnlyDictionary<string, string> ToFieldMap(IEnumerable<DocumentExtractionField> fields) =>
        ToFieldMap(fields.Select(f => new ExtractedField { Name = f.FieldName, Value = f.FieldValue }));
}
