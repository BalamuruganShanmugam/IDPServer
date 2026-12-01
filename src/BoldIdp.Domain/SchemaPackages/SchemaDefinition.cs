using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Field data types allowed in schema.json (FR-7D). JSON names are lowercase.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FieldDataType>))]
public enum FieldDataType
{
    [JsonStringEnumMemberName("string")] String = 0,
    [JsonStringEnumMemberName("number")] Number = 1,
    [JsonStringEnumMemberName("decimal")] Decimal = 2,
    [JsonStringEnumMemberName("integer")] Integer = 3,
    [JsonStringEnumMemberName("date")] Date = 4,
    [JsonStringEnumMemberName("boolean")] Boolean = 5,
    [JsonStringEnumMemberName("currency")] Currency = 6,
    [JsonStringEnumMemberName("table")] Table = 7,
    [JsonStringEnumMemberName("address")] Address = 8,
    [JsonStringEnumMemberName("array")] Array = 9,
    [JsonStringEnumMemberName("object")] Object = 10
}

/// <summary>One field of a schema (FR-7D). Contract only; no validation rule is executed.</summary>
public sealed record FieldDefinition
{
    [JsonConstructor]
    public FieldDefinition(
        string name,
        FieldDataType dataType,
        bool required,
        IReadOnlyList<string>? hints,
        string? pattern,
        IReadOnlyList<string>? allowedValues,
        int displayOrder,
        string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Field name is required.", nameof(name));
        if (!Enum.IsDefined(dataType))
            throw new ArgumentOutOfRangeException(nameof(dataType), "Unsupported field data type.");

        Name = name;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? SchemaFieldMetadata.DisplayNameFrom(name) : displayName.Trim();
        DataType = dataType;
        Required = required;
        Hints = hints is null ? Array.Empty<string>() : hints.ToArray();
        Pattern = pattern;
        AllowedValues = allowedValues?.ToArray();
        DisplayOrder = displayOrder;
    }

    public string Name { get; }

    /// <summary>Human-readable label. Never empty: generated from <see cref="Name"/> when none is given.</summary>
    public string DisplayName { get; }
    public FieldDataType DataType { get; }
    public bool Required { get; }
    public IReadOnlyList<string> Hints { get; }

    /// <summary>Optional regular expression; syntax is checked by <see cref="SchemaDefinitionChecks"/>.</summary>
    public string? Pattern { get; }

    /// <summary>Optional closed set of values; null means unrestricted.</summary>
    public IReadOnlyList<string>? AllowedValues { get; }

    public int DisplayOrder { get; }

    public bool Equals(FieldDefinition? other) =>
        other is not null
        && Name == other.Name && DisplayName == other.DisplayName && DataType == other.DataType && Required == other.Required
        && Pattern == other.Pattern && DisplayOrder == other.DisplayOrder
        && SequenceEquality.Equal(Hints, other.Hints)
        && SequenceEquality.Equal(AllowedValues, other.AllowedValues);

    public override int GetHashCode() => HashCode.Combine(
        Name, DisplayName, DataType, Required, Pattern, DisplayOrder, SequenceEquality.Hash(Hints), SequenceEquality.Hash(AllowedValues));
}

/// <summary>Field contract asset owned by a package (schema.json, FR-7D).</summary>
public sealed record SchemaDefinition
{
    [JsonConstructor]
    public SchemaDefinition(string schemaName, string documentType, IReadOnlyList<FieldDefinition> fields, IReadOnlyList<SchemaRuleDefinition>? rules = null)
    {
        if (string.IsNullOrWhiteSpace(schemaName))
            throw new ArgumentException("Schema name is required.", nameof(schemaName));
        if (string.IsNullOrWhiteSpace(documentType))
            throw new ArgumentException("Document type is required.", nameof(documentType));
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Any(f => f is null))
            throw new ArgumentException("Fields must not contain null.", nameof(fields));

        SchemaName = schemaName;
        DocumentType = documentType;
        Fields = fields.ToArray();
        Rules = rules is null ? Array.Empty<SchemaRuleDefinition>() : rules.ToArray();
    }

    public string SchemaName { get; }
    public string DocumentType { get; }
    public IReadOnlyList<FieldDefinition> Fields { get; }

    /// <summary>Business rules; empty when schema.json has no "rules" property (older packages).</summary>
    public IReadOnlyList<SchemaRuleDefinition> Rules { get; }

    public bool Equals(SchemaDefinition? other) =>
        other is not null && SchemaName == other.SchemaName && DocumentType == other.DocumentType
        && SequenceEquality.Equal(Fields, other.Fields) && SequenceEquality.Equal(Rules, other.Rules);

    public override int GetHashCode() => HashCode.Combine(SchemaName, DocumentType, SequenceEquality.Hash(Fields), SequenceEquality.Hash(Rules));
}
