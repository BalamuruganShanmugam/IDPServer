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
    PayloadBuildResult Build(MappingDefinition mapping, IReadOnlyDictionary<string, string> fieldValues);
}

/// <summary>
/// Direct mapping, default value assignment and required-field validation. Any other transform or a condition fails with
/// MappingValidationFailure. Keys are sorted so the same input always gives the same snapshot and hash.
/// </summary>
public sealed class PayloadBuilder : IPayloadBuilder
{
    public PayloadBuildResult Build(MappingDefinition mapping, IReadOnlyDictionary<string, string> fieldValues)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(fieldValues);
        var lookup = new Dictionary<string, string>(fieldValues, StringComparer.OrdinalIgnoreCase);
        var issues = new List<ExportMappingIssue>();
        var payload = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in mapping.Entries)
        {
            if (entry.Transform != MappingTransform.None || !string.IsNullOrWhiteSpace(entry.Condition))
            {
                issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.UnsupportedTransform, $"Unsupported transform or condition on '{entry.SchemaField}'."));
                return PayloadBuildResult.Failure(ExportMappingIssueCodes.UnsupportedTransform, issues);
            }

            var value = lookup.TryGetValue(entry.SchemaField, out var v) && !string.IsNullOrEmpty(v) ? v : entry.DefaultValue;
            if (string.IsNullOrEmpty(value))
            {
                if (entry.Required)
                {
                    issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.RequiredDestinationFieldMissing, $"Required destination field '{entry.TargetField}' has no value."));
                    return PayloadBuildResult.Failure(ExportMappingIssueCodes.RequiredDestinationFieldMissing, issues);
                }

                issues.Add(new(ExportIssueSeverity.Warning, ExportMappingIssueCodes.OptionalFieldMissing, $"Optional field '{entry.TargetField}' has no value."));
                continue;
            }

            payload[entry.TargetField] = value;
        }

        var snapshot = JsonSerializer.Serialize(payload);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
        return new PayloadBuildResult(true, snapshot, hash, null, issues);
    }
}
