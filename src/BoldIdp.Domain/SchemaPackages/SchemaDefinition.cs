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

/// <summary>
/// One field of a schema (FR-7D). Contract only; no validation rule is executed.
/// Structure follows the ABBYY Vantage field model (FR-7D.1): a <see cref="FieldDataType.Table"/> holds its columns in
/// <see cref="Children"/>, an <see cref="FieldDataType.Object"/> field is a Group whose <see cref="Children"/> are fields, tables
/// or groups, and <see cref="MultipleItems"/> is ABBYY's "Allow multiple items". The rules are checked by <see cref="SchemaFieldStructure"/>.
/// </summary>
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
        string? displayName = null,
        bool multipleItems = false,
        IReadOnlyList<FieldDefinition>? children = null)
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
        MultipleItems = multipleItems;
        if (children is not null && children.Any(c => c is null))
            throw new ArgumentException("Children must not contain null.", nameof(children));
        Children = children is null ? Array.Empty<FieldDefinition>() : children.ToArray();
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

    /// <summary>ABBYY "Allow multiple items": the field (or group) can occur more than once. Not allowed on a table or a table column.</summary>
    public bool MultipleItems { get; }

    /// <summary>Columns of a table, or members of a group. Empty for every other type; never null.</summary>
    public IReadOnlyList<FieldDefinition> Children { get; }

    public bool Equals(FieldDefinition? other) =>
        other is not null
        && Name == other.Name && DisplayName == other.DisplayName && DataType == other.DataType && Required == other.Required
        && Pattern == other.Pattern && DisplayOrder == other.DisplayOrder && MultipleItems == other.MultipleItems
        && SequenceEquality.Equal(Hints, other.Hints)
        && SequenceEquality.Equal(AllowedValues, other.AllowedValues)
        && SequenceEquality.Equal(Children, other.Children);

    public override int GetHashCode() => HashCode.Combine(
        HashCode.Combine(Name, DisplayName, DataType, Required, Pattern, DisplayOrder, MultipleItems),
        SequenceEquality.Hash(Hints), SequenceEquality.Hash(AllowedValues), SequenceEquality.Hash(Children));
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
