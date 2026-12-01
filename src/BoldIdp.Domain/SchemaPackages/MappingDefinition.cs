using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Target system category for a mapping (FR-7F). A configuration name only; no integration exists.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MappingDestination>))]
public enum MappingDestination
{
    SAP = 0,
    Dynamics365 = 1,
    NetSuite = 2,
    Oracle = 3,
    Salesforce = 4,
    Custom = 5,
    CustomApi = 6
}

/// <summary>Transform names (FR-7F). Names only; nothing is executed or evaluated.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MappingTransform>))]
public enum MappingTransform
{
    [JsonStringEnumMemberName("none")] None = 0,
    [JsonStringEnumMemberName("dateISO")] DateIso = 1,
    [JsonStringEnumMemberName("currency")] Currency = 2,
    [JsonStringEnumMemberName("lookup")] Lookup = 3,
    [JsonStringEnumMemberName("uppercase")] Uppercase = 4,
    [JsonStringEnumMemberName("trim")] Trim = 5,
    [JsonStringEnumMemberName("custom")] Custom = 6,
    [JsonStringEnumMemberName("lowercase")] Lowercase = 7,
    [JsonStringEnumMemberName("properCase")] ProperCase = 8,
    [JsonStringEnumMemberName("dateFormat")] DateFormat = 9,
    [JsonStringEnumMemberName("numberFormat")] NumberFormat = 10,
    [JsonStringEnumMemberName("number")] Number = 11
}

/// <summary>One schema-field to target-field mapping entry (FR-7F).</summary>
public sealed record MappingEntryDefinition
{
    [JsonConstructor]
    public MappingEntryDefinition(
        string schemaField,
        string targetField,
        MappingTransform transform = MappingTransform.None,
        bool placeholder = false,
        string? description = null,
        string? condition = null,
        string? defaultValue = null,
        bool required = false)
    {
        if (string.IsNullOrWhiteSpace(schemaField))
            throw new ArgumentException("Schema field is required.", nameof(schemaField));
        if (string.IsNullOrWhiteSpace(targetField))
            throw new ArgumentException("Target field is required.", nameof(targetField));
        if (!Enum.IsDefined(transform))
            throw new ArgumentOutOfRangeException(nameof(transform), "Unsupported transform.");
        if (targetField.Length > 100)
            throw new ArgumentException("Target field must not exceed 100 characters.", nameof(targetField));
        if (description is not null && description.Length > 500)
            throw new ArgumentException("Description must not exceed 500 characters.", nameof(description));
        if (condition is not null && condition.Length > 1000)
            throw new ArgumentException("Condition must not exceed 1000 characters.", nameof(condition));
        if (defaultValue is not null && defaultValue.Length > 500)
            throw new ArgumentException("Default value must not exceed 500 characters.", nameof(defaultValue));

        SchemaField = schemaField;
        TargetField = targetField;
        Transform = transform;
        Placeholder = placeholder;
        Description = description;
        Condition = condition;
        DefaultValue = defaultValue;
        Required = required;
    }

    public string SchemaField { get; }
    public string TargetField { get; }
    public MappingTransform Transform { get; }

    /// <summary>True when the entry is a template placeholder to be completed by an administrator.</summary>
    public bool Placeholder { get; }
    public string? Description { get; }
    public string? Condition { get; }
    public string? DefaultValue { get; }
    public bool Required { get; }
}

/// <summary>HTTP methods an API destination may use.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ApiHttpMethod>))]
public enum ApiHttpMethod
{
    POST = 0,
    PUT = 1,
    PATCH = 2
}

/// <summary>Where a <see cref="MappingDestination.CustomApi"/> mapping sends data. Configuration only; nothing is called.</summary>
public sealed record ApiConfigurationDefinition
{
    [JsonConstructor]
    public ApiConfigurationDefinition(string? endpointUrl, ApiHttpMethod httpMethod = ApiHttpMethod.POST)
    {
        if (!Enum.IsDefined(httpMethod))
            throw new ArgumentOutOfRangeException(nameof(httpMethod), "Unsupported HTTP method.");
        EndpointUrl = endpointUrl?.Trim() ?? string.Empty;
        HttpMethod = httpMethod;
    }

    public string EndpointUrl { get; }
    public ApiHttpMethod HttpMethod { get; }

    /// <summary>Blank is allowed while drafting. A value must be an absolute https URL (no credentials, no fragment) so a saved configuration cannot point at plain-text or embedded-credential endpoints.</summary>
    public static IReadOnlyList<string> Check(ApiConfigurationDefinition? api)
    {
        if (api is null || api.EndpointUrl.Length == 0) return [];
        if (api.EndpointUrl.Length > 2000) return ["Endpoint URL must not exceed 2000 characters."];
        if (!Uri.TryCreate(api.EndpointUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return ["Endpoint URL must be an absolute https URL."];
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            return ["Endpoint URL must not contain credentials or a fragment."];
        return [];
    }
}

/// <summary>Destination mapping asset owned by a package (mappings/*.json, FR-7F). Configuration only.</summary>
public sealed record MappingDefinition
{
    [JsonConstructor]
    public MappingDefinition(MappingDestination destination, IReadOnlyList<MappingEntryDefinition> entries, ApiConfigurationDefinition? apiConfiguration = null)
    {
        if (!Enum.IsDefined(destination))
            throw new ArgumentOutOfRangeException(nameof(destination), "Unsupported destination.");
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Any(e => e is null))
            throw new ArgumentException("Entries must not contain null.", nameof(entries));
        Destination = destination;
        Entries = entries.ToArray();
        ApiConfiguration = apiConfiguration;
    }

    public MappingDestination Destination { get; }
    public IReadOnlyList<MappingEntryDefinition> Entries { get; }

    /// <summary>Endpoint and HTTP method; used by the <see cref="MappingDestination.CustomApi"/> destination, null otherwise.</summary>
    public ApiConfigurationDefinition? ApiConfiguration { get; }

    public bool Equals(MappingDefinition? other) =>
        other is not null && Destination == other.Destination && ApiConfiguration == other.ApiConfiguration && SequenceEquality.Equal(Entries, other.Entries);

    public override int GetHashCode() => HashCode.Combine(Destination, ApiConfiguration, SequenceEquality.Hash(Entries));
}

/// <summary>Pure structural check for <see cref="MappingDefinition"/> (FR-7F). Returns errors; never throws for invalid content.</summary>
public static class MappingDefinitionChecks
{
    private static readonly System.Text.RegularExpressions.Regex TargetFieldNameRegex =
        new("^[A-Za-z_][A-Za-z0-9_:\\.-]{0,99}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly System.Text.RegularExpressions.Regex ConditionExpressionRegex =
        new("^[A-Za-z0-9_\\s\\.\\-()=!<>:&|\"'\\[\\],+/*%]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Each entry's SchemaField must exist in the schema (case-insensitive).</summary>
    public static IReadOnlyList<string> CheckSchemaReferences(MappingDefinition mapping, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(schema);
        // FR-7D.6: an entry names a top-level field (a table, list or group is mapped whole) or a dotted path into groups.
        var names = new HashSet<string>(MappableFields(schema), StringComparer.OrdinalIgnoreCase);
        return mapping.Entries
            .Where(e => !names.Contains(e.SchemaField))
            .Select(e => $"Unknown schema field in mapping: {e.SchemaField}")
            .ToList();
    }

    /// <summary>
    /// Schema fields an export mapping can name (FR-7D.6): every top-level field, and the members of non-repeating groups by dotted
    /// path. Table columns and repeating-group members travel inside their table or group.
    /// </summary>
    public static IEnumerable<string> MappableFields(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        IEnumerable<string> Members(IReadOnlyList<FieldDefinition> fields, string parent) =>
            fields.SelectMany(f => f.DataType == FieldDataType.Object && !f.MultipleItems
                ? new[] { $"{parent}.{f.Name}" }.Concat(Members(f.Children, $"{parent}.{f.Name}"))
                : [$"{parent}.{f.Name}"]);
        foreach (var field in schema.Fields)
        {
            yield return field.Name;
            if (field.DataType == FieldDataType.Object && !field.MultipleItems)
                foreach (var member in Members(field.Children, field.Name)) yield return member;
        }
    }

    public static IReadOnlyList<string> Check(MappingDefinition mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var errors = new List<string>();
        errors.AddRange(ApiConfigurationDefinition.Check(mapping.ApiConfiguration));

        if (mapping.Entries.Count == 0)
            errors.Add($"Mapping '{mapping.Destination}' must contain at least one entry.");

        foreach (var entry in mapping.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.TargetField))
                errors.Add($"Target field is required for schema field '{entry.SchemaField}'.");
            else if (!TargetFieldNameRegex.IsMatch(entry.TargetField))
                errors.Add($"Target field '{entry.TargetField}' is not valid for destination '{mapping.Destination}'.");

            if (entry.Description is not null && entry.Description.Length > 500)
                errors.Add($"Description exceeds 500 characters for schema field '{entry.SchemaField}'.");

            if (entry.Condition is not null)
            {
                if (entry.Condition.Length > 1000)
                    errors.Add($"Condition exceeds 1000 characters for schema field '{entry.SchemaField}'.");
                else if (!ConditionExpressionRegex.IsMatch(entry.Condition))
                    errors.Add($"Condition contains unsupported characters for schema field '{entry.SchemaField}'.");
            }

            if (entry.DefaultValue is not null && entry.DefaultValue.Length > 500)
                errors.Add($"Default value exceeds 500 characters for schema field '{entry.SchemaField}'.");
        }

        return errors;
    }
}

