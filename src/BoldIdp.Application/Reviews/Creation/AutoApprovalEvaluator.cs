using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Creation;

public sealed record AutoApprovalResult(bool AutoApprove, IReadOnlyList<string> Reasons);

/// <summary>
/// Phase 1 auto approval (S-012). A document is approved when every mandatory field has a value and its confidence is at or above
/// the field's configured threshold (default 0.90). Nothing else is considered: no business rules, table rules or severity.
/// Table columns are not evaluated, because a table has many rows and no single value.
/// <para>
/// A schema with no mandatory fields is judged on the fields it did find instead: at least one schema field must have a value, and every
/// field that has one must meet its threshold. Without this, a schema whose fields are all optional approved every document, even with no
/// values or very low confidence, and no review was ever created for it.
/// </para>
/// </summary>
public static class AutoApprovalEvaluator
{
    public const decimal DefaultThreshold = 0.90m;

    /// <summary>The reason given when a document is not auto approved because no schema recognised it.</summary>
    public const string UnclassifiedReason = "Document type is Unknown: no schema recognised the document";

    /// <summary>
    /// True when the document landed on the Document Classifier fallback: its classified type is Unknown (or missing), or the schema
    /// it was extracted with has the Unknown type. Such a document is never auto approved, however well its fields were extracted:
    /// the classifier never scores an Unknown package, so nothing confirmed what the document is, and a person must check it.
    /// </summary>
    public static bool IsUnclassified(string? classifiedType, string? schemaDocumentType) =>
        string.IsNullOrWhiteSpace(classifiedType)
        || string.Equals(classifiedType.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase)
        || string.Equals(schemaDocumentType?.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <see cref="Evaluate(SchemaDefinition?, IEnumerable{ValueTuple{string, string?, decimal}})"/> for a classified document: an
    /// unclassified one (see <see cref="IsUnclassified"/>) is refused before its fields are looked at.
    /// </summary>
    public static AutoApprovalResult Evaluate(string? classifiedType, SchemaPackage? package, IEnumerable<(string Name, string? Value, decimal Confidence)> fields) =>
        IsUnclassified(classifiedType, package?.DocumentType)
            ? new AutoApprovalResult(false, [UnclassifiedReason])
            : Evaluate(package?.Schema, fields);

    public static AutoApprovalResult Evaluate(SchemaDefinition? schema, IEnumerable<(string Name, string? Value, decimal Confidence)> fields)
    {
        if (schema is null)
        {
            return new AutoApprovalResult(false, ["No schema to evaluate"]);
        }

        var byName = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value, confidence) in fields)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)) continue;
            var normalized = ConfidenceCalculator.Normalize(confidence);
            if (!byName.TryGetValue(name, out var existing) || normalized > existing) byName[name] = normalized;
        }

        var reasons = new List<string>();
        if (!HasRequiredField(schema.Fields))
        {
            JudgeFoundFields(schema.Fields, null);
            return new AutoApprovalResult(reasons.Count == 0, reasons);
        }

        Walk(schema.Fields, null);
        return new AutoApprovalResult(reasons.Count == 0, reasons);

        void JudgeFoundFields(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions, string? parent)
        {
            var found = 0;
            Judge(definitions, parent);
            if (found == 0) reasons.Add("No mandatory fields, and no schema field has a value");

            void Judge(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> defs, string? prefix)
            {
                foreach (var def in defs)
                {
                    var path = prefix is null ? def.Name : $"{prefix}.{def.Name}";
                    if (def.DataType == FieldDataType.Table) continue;
                    if (def.DataType == FieldDataType.Object) { Judge(def.Children, path); continue; }
                    if (!byName.TryGetValue(path, out var confidence)) continue;

                    found++;
                    var threshold = def.ConfidenceThreshold is > 0 ? def.ConfidenceThreshold.Value / 100m : DefaultThreshold;
                    if (confidence < threshold) reasons.Add($"{path}: confidence {confidence:0.##} below {threshold:0.##}");
                }
            }
        }

        static bool HasRequiredField(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions) =>
            definitions.Any(d => d.DataType != FieldDataType.Table && (d.DataType == FieldDataType.Object ? HasRequiredField(d.Children) : d.Required));

        void Walk(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions, string? parent)
        {
            foreach (var def in definitions)
            {
                var path = parent is null ? def.Name : $"{parent}.{def.Name}";
                if (def.DataType == FieldDataType.Table) continue;
                if (def.DataType == FieldDataType.Object) { Walk(def.Children, path); continue; }
                if (!def.Required) continue;

                if (!byName.TryGetValue(path, out var confidence))
                {
                    reasons.Add($"{path}: missing");
                    continue;
                }

                var threshold = def.ConfidenceThreshold is > 0 ? def.ConfidenceThreshold.Value / 100m : DefaultThreshold;
                if (confidence < threshold) reasons.Add($"{path}: confidence {confidence:0.##} below {threshold:0.##}");
            }
        }
    }
}
