using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Field data types allowed in schema.json (FR-7D). JSON names are lowercase.</summary>
[JsonConverter(typeof(FieldDataTypeConverter))]
public enum FieldDataType
{
    String = 0,
    Number = 1,
    Decimal = 2,
    Integer = 3,
    Date = 4,
    Boolean = 5,
    Table = 7,
    Object = 10
}

/// <summary>
/// Reads and writes the lowercase type names. Schemas stored before Currency, Address and Array were removed still load:
/// "currency" reads as Number, "address" and "array" as String.
/// </summary>
public sealed class FieldDataTypeConverter : JsonConverter<FieldDataType>
{
    public override FieldDataType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Field data type must be a string.");
        var text = reader.GetString() ?? "";
        switch (text.ToLowerInvariant())
        {
            case "currency": return FieldDataType.Number;
            case "address" or "array": return FieldDataType.String;
        }
        if (Enum.TryParse<FieldDataType>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) && !int.TryParse(text, out _))
            return value;
        throw new JsonException($"Unsupported field data type '{text}'.");
    }

    public override void Write(Utf8JsonWriter writer, FieldDataType value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString().ToLowerInvariant());
}

/// <summary>
/// One field of a schema (FR-7D). Contract only; no validation rule is executed.
/// Structure follows the ABBYY Vantage field model (FR-7D.1): a <see cref="FieldDataType.Table"/> holds its columns in
/// <see cref="Children"/>, an <see cref="FieldDataType.Object"/> field is a Group whose <see cref="Children"/> are fields, tables
/// or groups (a plain nested container). The rules are checked by <see cref="SchemaFieldStructure"/>.
/// </summary>
public sealed record FieldDefinition
{
    [JsonConstructor]
    public FieldDefinition(
        string name,
        FieldDataType dataType,
        bool required,
        IReadOnlyList<string>? hints,
        int displayOrder,
        string? displayName = null,
        IReadOnlyList<FieldDefinition>? children = null,
        int? confidenceThreshold = null,
        string? id = null)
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
        DisplayOrder = displayOrder;
        ConfidenceThreshold = confidenceThreshold;
        Id = string.IsNullOrWhiteSpace(id) ? null : id.Trim();
        if (children is not null && children.Any(c => c is null))
            throw new ArgumentException("Children must not contain null.", nameof(children));
        Children = children is null ? Array.Empty<FieldDefinition>() : children.ToArray();
    }

    /// <summary>
    /// Permanent identity of the field, kept when it is renamed or moved. A save compares fields by it, so a rename is never mistaken
    /// for a removal plus a new field. Null on fields saved before ids existed; a save gives them one. Not part of equality.
    /// </summary>
    public string? Id { get; init; }

    public string Name { get; }

    /// <summary>Human-readable label. Never empty: generated from <see cref="Name"/> when none is given.</summary>
    public string DisplayName { get; }
    public FieldDataType DataType { get; }
    public bool Required { get; }
    public IReadOnlyList<string> Hints { get; }

    public int DisplayOrder { get; }

    /// <summary>Optional per-field Auto Accepted cutoff (50–100%). Null uses the default (90%).</summary>
    public int? ConfidenceThreshold { get; }

    /// <summary>Columns of a table, or members of a group. Empty for every other type; never null.</summary>
    public IReadOnlyList<FieldDefinition> Children { get; }

    /// <summary>
    /// The field holds personal or bank data: when AI masking is on, its values are replaced by placeholders before any text is sent to AI
    /// (requirements FR-7). Written to schema.json only when true, so existing schemas are unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Sensitive { get; init; }

    public bool Equals(FieldDefinition? other) =>
        other is not null
        && Name == other.Name && DisplayName == other.DisplayName && DataType == other.DataType && Required == other.Required
        && DisplayOrder == other.DisplayOrder && ConfidenceThreshold == other.ConfidenceThreshold && Sensitive == other.Sensitive
        && SequenceEquality.Equal(Hints, other.Hints)
        && SequenceEquality.Equal(Children, other.Children);

    public override int GetHashCode() => HashCode.Combine(
        HashCode.Combine(Name, DisplayName, DataType, Required, DisplayOrder, ConfidenceThreshold, Sensitive),
        SequenceEquality.Hash(Hints), SequenceEquality.Hash(Children));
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
