using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>Classifier part of the Schema Designer contract: the designer-level settings only. Keywords and patterns keep their own endpoints.</summary>
public sealed record DesignerClassifierDto(int MinimumMatchScore, bool AutoAssignSchema, IReadOnlyList<ClassificationFieldDto> ClassificationFields);

/// <summary>Validation part: the rules (same shape as GET validation) and the review settings.</summary>
public sealed record DesignerValidationDto(IReadOnlyList<ValidationRuleDefinition> Rules, ReviewSettingsDefinition ReviewSettings);

public sealed record DesignerApiConfigurationDto(string? EndpointUrl, string? HttpMethod);

public sealed record DesignerFieldMappingDto(string? SchemaFieldName, string? ApiFieldName, string? Transform, bool? Required, string? DefaultValue);

/// <summary>Export mapping part. <c>DestinationType</c> is "CustomApi"; other destinations are preserved untouched by a save.</summary>
public sealed record DesignerExportMappingDto(string? DestinationType, DesignerApiConfigurationDto? ApiConfiguration, IReadOnlyList<DesignerFieldMappingDto>? Mappings);

/// <summary>The combined Schema Designer payload: <c>{ "classifier": {}, "validation": {}, "exportMapping": {} }</c>. Every part is optional on save; a missing part is left unchanged.</summary>
public sealed record SchemaDesignerConfigurationDto(DesignerClassifierDto? Classifier, DesignerValidationDto? Validation, DesignerExportMappingDto? ExportMapping);

public static class SchemaDesignerConfigurationMapper
{
    private static string TransformName(MappingTransform t) => t == MappingTransform.DateIso ? "DateISO" : t.ToString();

    public static SchemaDesignerConfigurationDto ToDto(SchemaPackage p)
    {
        var c = p.Classifier;
        var custom = p.Mappings.FirstOrDefault(m => m.Destination == MappingDestination.CustomApi);
        return new SchemaDesignerConfigurationDto(
            new DesignerClassifierDto(c.MinimumMatchScore ?? 0, c.AutoAssignSchema,
                c.ClassificationFields.Select(f => new ClassificationFieldDto(f.FieldName, f.Enabled, f.Weight.ToString())).ToArray()),
            new DesignerValidationDto(p.ValidationRules, p.ReviewSettings),
            new DesignerExportMappingDto(
                nameof(MappingDestination.CustomApi),
                new DesignerApiConfigurationDto(custom?.ApiConfiguration?.EndpointUrl ?? string.Empty, (custom?.ApiConfiguration?.HttpMethod ?? ApiHttpMethod.POST).ToString()),
                (custom?.Entries ?? []).Select(e => new DesignerFieldMappingDto(e.SchemaField, e.TargetField, TransformName(e.Transform), e.Required, e.DefaultValue ?? string.Empty)).ToArray()));
    }

    /// <summary>Applies the supplied parts to the package. Throws <see cref="ArgumentException"/> (reported as 422) for invalid content.</summary>
    public static SchemaPackage Apply(SchemaPackage p, PackageMetadata m, SchemaDesignerConfigurationDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var classifier = p.Classifier;
        var rules = p.ValidationRules;
        var review = p.ReviewSettings;
        var mappings = p.Mappings.ToList();
        var errors = new List<string>();

        if (dto.Classifier is { } c)
        {
            var current = p.Classifier;
            var parsed = ClassifierDtoMapper.ToDefinition(new ClassifierDto(
                current.Keywords.Select(k => new KeywordDto(k.Term, k.Weight)).ToArray(),
                current.RegexPatterns, current.ExamplePhrases, null,
                current.ConfidenceRules.Select(r => new ConfidenceRuleDto(r.Name, r.Weight)).ToArray(),
                new LlmEscalationDto(current.LlmEscalation.Enabled, current.LlmEscalation.Threshold, current.LlmEscalation.Provider),
                c.MinimumMatchScore, c.AutoAssignSchema, c.ClassificationFields, current.NeverSendToAi));
            errors.AddRange(parsed.Errors);
            if (parsed.Classifier is not null)
            {
                classifier = parsed.Classifier;
                errors.AddRange(ClassifierDefinitionChecks.CheckSchemaReferences(classifier, p.Schema));
            }
        }

        if (dto.Validation is { } v)
        {
            rules = v.Rules ?? [];
            review = v.ReviewSettings ?? ReviewSettingsDefinition.Default;
            foreach (var rule in rules) errors.AddRange(ValidationRuleDefinitionChecks.Check(rule, p.Schema.Fields));
        }

        if (dto.ExportMapping is { } e)
        {
            if (!string.IsNullOrWhiteSpace(e.DestinationType) && !string.Equals(e.DestinationType, nameof(MappingDestination.CustomApi), StringComparison.OrdinalIgnoreCase))
                errors.Add("exportMapping.destinationType must be CustomApi.");
            else
            {
                var method = ApiHttpMethod.POST;
                if (e.ApiConfiguration?.HttpMethod is { Length: > 0 } hm && !Enum.TryParse(hm, true, out method))
                    errors.Add("apiConfiguration.httpMethod must be POST, PUT or PATCH.");
                var api = new ApiConfigurationDefinition(e.ApiConfiguration?.EndpointUrl, method);
                errors.AddRange(ApiConfigurationDefinition.Check(api));

                var entries = new List<MappingEntryDefinition>();
                foreach (var x in e.Mappings ?? [])
                {
                    if (string.IsNullOrWhiteSpace(x.SchemaFieldName) || string.IsNullOrWhiteSpace(x.ApiFieldName))
                    { errors.Add("Each mapping needs schemaFieldName and apiFieldName."); continue; }
                    if (!Enum.TryParse<MappingTransform>(string.IsNullOrWhiteSpace(x.Transform) ? "None" : x.Transform, true, out var t) || !Enum.IsDefined(t))
                    { errors.Add($"Mapping '{x.SchemaFieldName}' has an unsupported transform '{x.Transform}'."); continue; }
                    try
                    {
                        entries.Add(new MappingEntryDefinition(x.SchemaFieldName.Trim(), x.ApiFieldName.Trim(), t, false, null, null,
                            string.IsNullOrEmpty(x.DefaultValue) ? null : x.DefaultValue, x.Required ?? false));
                    }
                    catch (ArgumentException ex) { errors.Add(ex.Message); }
                }

                if (errors.Count == 0)
                {
                    var replacement = new MappingDefinition(MappingDestination.CustomApi, entries, api);
                    errors.AddRange(MappingDefinitionChecks.CheckSchemaReferences(replacement, p.Schema));
                    var at = mappings.FindIndex(x => x.Destination == MappingDestination.CustomApi);
                    if (entries.Count == 0 && string.IsNullOrEmpty(api.EndpointUrl))
                    { if (at >= 0) mappings.RemoveAt(at); }
                    else if (at >= 0) mappings[at] = replacement;
                    else mappings.Add(replacement);
                }
            }
        }

        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors.Distinct()));
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, classifier, p.Documentation, mappings, p.Tests, rules, p.TestAssetFiles, review);
    }
}

/// <summary>Saves the Schema Designer's classifier, validation and export mapping in one step.</summary>
public sealed record DesignerConfigurationArtifactChange(SchemaDesignerConfigurationDto Configuration) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m) => SchemaDesignerConfigurationMapper.Apply(p, m, Configuration);
}

/// <summary>Saves validation.json from either the earlier array of rules or <c>{ "rules": [], "reviewSettings": {} }</c>.</summary>
public sealed record ValidationDocumentArtifactChange(JsonElement Body) : PackageArtifactChange
{
    internal override SchemaPackage Apply(SchemaPackage p, PackageMetadata m)
    {
        ValidationArtifactDefinition parsed;
        try { parsed = ValidationArtifactDefinition.Parse(Body, JsonSerializerOptions.Web); }
        catch (JsonException ex) { throw new ArgumentException("Validation content is invalid: " + ex.Message); }
        var review = Body.ValueKind == JsonValueKind.Array ? p.ReviewSettings : parsed.ReviewSettings;
        return new SchemaPackage(m, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, parsed.Rules, p.TestAssetFiles, review);
    }
}
