using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Exports;

/// <summary>Outcome of building the outbound payload. <see cref="Snapshot"/> is the final outbound JSON, not extraction data.</summary>
public sealed record PayloadBuildResult(bool Success, string Snapshot, string Hash, string? FailureCode, IReadOnlyList<ExportMappingIssue> Issues)
{
    public static PayloadBuildResult Failure(string code, IReadOnlyList<ExportMappingIssue> issues) => new(false, string.Empty, string.Empty, code, issues);
}

/// <summary>Builds the final outbound payload from an export mapping and the approved field values (S-009A §6, §29).</summary>
public interface IPayloadBuilder
{
    /// <param name="fieldValues">The schema-shaped payload (<see cref="StructuredPayload"/>). A mapping entry's schema field names a
    /// top-level field or a dotted path into groups; a table, list or group is mapped whole.</param>
    PayloadBuildResult Build(MappingDefinition mapping, System.Text.Json.Nodes.JsonObject fieldValues);
}

/// <summary>
/// Direct mapping, default value assignment and required-field validation. Any other transform or a condition fails with
/// MappingValidationFailure. Keys are sorted so the same input always gives the same snapshot and hash.
/// </summary>
public sealed class PayloadBuilder : IPayloadBuilder
{
    public PayloadBuildResult Build(MappingDefinition mapping, System.Text.Json.Nodes.JsonObject fieldValues)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(fieldValues);
        var issues = new List<ExportMappingIssue>();
        var payload = new SortedDictionary<string, System.Text.Json.Nodes.JsonNode?>(StringComparer.Ordinal);

        foreach (var entry in mapping.Entries)
        {
            if (entry.Transform != MappingTransform.None || !string.IsNullOrWhiteSpace(entry.Condition))
            {
                issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.UnsupportedTransform, $"Unsupported transform or condition on '{entry.SchemaField}'."));
                return PayloadBuildResult.Failure(ExportMappingIssueCodes.UnsupportedTransform, issues);
            }

            var node = Find(fieldValues, entry.SchemaField);
            if (IsEmpty(node) && !string.IsNullOrEmpty(entry.DefaultValue)) node = System.Text.Json.Nodes.JsonValue.Create(entry.DefaultValue);
            if (IsEmpty(node))
            {
                if (entry.Required)
                {
                    issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.RequiredDestinationFieldMissing, $"Required destination field '{entry.TargetField}' has no value."));
                    return PayloadBuildResult.Failure(ExportMappingIssueCodes.RequiredDestinationFieldMissing, issues);
                }

                issues.Add(new(ExportIssueSeverity.Warning, ExportMappingIssueCodes.OptionalFieldMissing, $"Optional field '{entry.TargetField}' has no value."));
                continue;
            }

            payload[entry.TargetField] = node!.DeepClone();
        }

        var snapshot = JsonSerializer.Serialize(payload);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
        return new PayloadBuildResult(true, snapshot, hash, null, issues);
    }

    // Top-level names and dotted group paths, matched ignoring case.
    private static System.Text.Json.Nodes.JsonNode? Find(System.Text.Json.Nodes.JsonObject root, string path)
    {
        System.Text.Json.Nodes.JsonNode? current = root;
        foreach (var segment in path.Split('.'))
        {
            if (current is not System.Text.Json.Nodes.JsonObject obj) return null;
            current = obj.FirstOrDefault(p => string.Equals(p.Key, segment, StringComparison.OrdinalIgnoreCase)).Value;
        }

        return current;
    }

    private static bool IsEmpty(System.Text.Json.Nodes.JsonNode? node) => node switch
    {
        null => true,
        System.Text.Json.Nodes.JsonArray a => a.Count == 0,
        System.Text.Json.Nodes.JsonValue v => v.TryGetValue<string>(out var s) && string.IsNullOrEmpty(s),
        _ => false,
    };
}
