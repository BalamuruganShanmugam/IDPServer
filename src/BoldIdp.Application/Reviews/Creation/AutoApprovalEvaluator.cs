using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Creation;

public sealed record AutoApprovalResult(bool AutoApprove, IReadOnlyList<string> Reasons);

/// <summary>
/// Phase 1 auto approval (S-012). A document is approved when every mandatory field has a value and its confidence is at or above
/// the field's configured threshold (default 0.90). Nothing else is considered: no business rules, table rules or severity.
/// Table columns are not evaluated, because a table has many rows and no single value.
/// </summary>
public static class AutoApprovalEvaluator
{
    public const decimal DefaultThreshold = 0.90m;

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
        Walk(schema.Fields, null);
        return new AutoApprovalResult(reasons.Count == 0, reasons);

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
