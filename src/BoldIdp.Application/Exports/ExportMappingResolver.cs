using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Exports;

public enum ExportIssueSeverity
{
    Warning = 0,
    Blocking = 1
}

/// <summary>One validation finding. <see cref="Code"/> is a stable name such as MappingValidationFailure or UnusedFieldMapping.</summary>
public sealed record ExportMappingIssue(ExportIssueSeverity Severity, string Code, string Message);

/// <summary>Issue codes of the Export Mapping Runtime (S-009A §6).</summary>
public static class ExportMappingIssueCodes
{
    public const string MappingMissing = "MappingMissing";
    public const string DestinationMissing = "DestinationMissing";
    public const string ConfigurationInvalid = "ConfigurationInvalid";
    public const string InvalidTransformation = "InvalidTransformation";
    public const string UnsupportedTransform = "MappingValidationFailure";
    public const string RequiredDestinationFieldMissing = "RequiredDestinationFieldMissing";
    public const string OptionalFieldMissing = "OptionalFieldMissing";
    public const string UnusedFieldMapping = "UnusedFieldMapping";
    public const string UnusedSourceField = "UnusedSourceField";
}

/// <summary>
/// Result of resolving the active export mapping. <see cref="Mapping"/> is the unchanged package <see cref="MappingDefinition"/>.
/// Export is permitted only when <see cref="IsValid"/>; warnings never block.
/// </summary>
public sealed record ExportMappingResolution(
    SchemaPackage? Package,
    MappingDefinition? Mapping,
    string? MappingId,
    string? MappingVersion,
    string? DestinationId,
    IReadOnlyList<ExportMappingIssue> Issues)
{
    public bool IsValid => Mapping is not null && Issues.All(i => i.Severity != ExportIssueSeverity.Blocking);

    public IEnumerable<ExportMappingIssue> Blocking => Issues.Where(i => i.Severity == ExportIssueSeverity.Blocking);

    public IEnumerable<ExportMappingIssue> Warnings => Issues.Where(i => i.Severity == ExportIssueSeverity.Warning);

    /// <summary>Code of the first blocking issue; null when valid.</summary>
    public string? FailureCode => Blocking.FirstOrDefault()?.Code;
}

/// <summary>Resolves the active export mapping for a schema and validates it (S-009A §6).</summary>
public interface IExportMappingResolver
{
    Task<ExportMappingResolution> ResolveAsync(string? schemaName, CancellationToken cancellationToken = default);
}

/// <summary>
/// Sprint 1 resolver: reads the existing schema package (single enabled package per schema name), takes its single CustomApi mapping,
/// and reports blocking errors and warnings. Mapping id and destination id are "{PackageId}:{Destination}", the version is the package version.
/// </summary>
public sealed class ExportMappingResolver : IExportMappingResolver
{
    private readonly ISchemaPackageRepository _packages;

    public ExportMappingResolver(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<ExportMappingResolution> ResolveAsync(string? schemaName, CancellationToken cancellationToken = default)
    {
        var package = string.IsNullOrWhiteSpace(schemaName) ? null : await FindPackageAsync(schemaName, cancellationToken);
        if (package is null || package.Mappings.Count == 0)
        {
            return Blocked(package, null, null, null, null, ExportMappingIssueCodes.MappingMissing, "No active export mapping found.");
        }

        var version = package.PackageVersion.ToString();
        var customApi = package.Mappings.Where(m => m.Destination == MappingDestination.CustomApi).ToList();
        if (customApi.Count == 0)
        {
            return Blocked(package, null, null, version, null, ExportMappingIssueCodes.DestinationMissing, "Destination configuration not found.");
        }

        var mapping = customApi[0];
        var id = $"{package.PackageId.Value}:{mapping.Destination}";
        var issues = new List<ExportMappingIssue>();
        if (customApi.Count > 1 || string.IsNullOrWhiteSpace(mapping.ApiConfiguration?.EndpointUrl) || ApiConfigurationDefinition.Check(mapping.ApiConfiguration).Count > 0)
        {
            issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.ConfigurationInvalid, "Exactly one valid destination configuration is required."));
        }

        foreach (var entry in mapping.Entries)
        {
            // Sprint 1 supports direct mapping, default value and required-field validation only.
            if (entry.Transform != MappingTransform.None)
            {
                issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.UnsupportedTransform, $"Transform '{entry.Transform}' on '{entry.SchemaField}' is not supported."));
            }

            if (!string.IsNullOrWhiteSpace(entry.Condition))
            {
                issues.Add(new(ExportIssueSeverity.Blocking, ExportMappingIssueCodes.UnsupportedTransform, $"Conditional expression on '{entry.SchemaField}' is not supported."));
            }
        }

        var schemaFields = new HashSet<string>(MappingDefinitionChecks.MappableFields(package.Schema), StringComparer.OrdinalIgnoreCase);
        // A group mapped whole covers its members, and a member mapped by path covers its group.
        bool Covered(string field) => mapping.Entries.Any(e => string.Equals(e.SchemaField, field, StringComparison.OrdinalIgnoreCase)
            || field.StartsWith(e.SchemaField + ".", StringComparison.OrdinalIgnoreCase) || e.SchemaField.StartsWith(field + ".", StringComparison.OrdinalIgnoreCase));
        var mapped = new HashSet<string>(mapping.Entries.Select(e => e.SchemaField), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in mapping.Entries.Where(e => !schemaFields.Contains(e.SchemaField)))
        {
            issues.Add(new(ExportIssueSeverity.Warning, ExportMappingIssueCodes.UnusedFieldMapping, $"Mapping for '{entry.SchemaField}' references no schema field."));
        }

        foreach (var field in schemaFields.Where(f => !mapped.Contains(f) && !Covered(f)))
        {
            issues.Add(new(ExportIssueSeverity.Warning, ExportMappingIssueCodes.UnusedSourceField, $"Schema field '{field}' is not mapped."));
        }

        return new ExportMappingResolution(package, mapping, id, version, id, issues);
    }

    private static ExportMappingResolution Blocked(SchemaPackage? package, MappingDefinition? mapping, string? id, string? version, string? destinationId, string code, string message) =>
        new(package, mapping, id, version, destinationId, [new ExportMappingIssue(ExportIssueSeverity.Blocking, code, message)]);

    private async Task<SchemaPackage?> FindPackageAsync(string schemaName, CancellationToken cancellationToken)
    {
        var records = await _packages.ListAsync(false, cancellationToken);
        return records.Select(r => r.Package).FirstOrDefault(p => p.Metadata.Enabled && string.Equals(p.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
    }
}
