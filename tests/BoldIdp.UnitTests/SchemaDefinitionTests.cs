using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaDefinitionTests
{
    private static FieldDefinition F(string name, int order, string? pattern = null, FieldDataType t = FieldDataType.String) =>
        new(name, t, true, new[] { "h" }, pattern, null, order);

    private static SchemaDefinition S(params FieldDefinition[] f) => new("Invoice Processing", "Invoice", f);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Field_Holds_All_Attributes()
    {
        var f = new FieldDefinition("Currency", FieldDataType.String, true, new[] { "ccy" }, "^[A-Z]{3}$", new[] { "USD", "EUR" }, 3);
        Assert.Equal("Currency", f.Name);
        Assert.Equal(FieldDataType.String, f.DataType);
        Assert.True(f.Required);
        Assert.Equal(new[] { "ccy" }, f.Hints);
        Assert.Equal("^[A-Z]{3}$", f.Pattern);
        Assert.Equal(new[] { "USD", "EUR" }, f.AllowedValues);
        Assert.Equal(3, f.DisplayOrder);
    }

    [Fact]
    public void Field_Optionals_Default()
    {
        var f = new FieldDefinition("A", FieldDataType.Table, false, null, null, null, 1);
        Assert.Empty(f.Hints);
        Assert.Null(f.Pattern);
        Assert.Null(f.AllowedValues);
    }

    [Fact]
    public void DataTypes_Cover_Spec()
    {
        Assert.Equal(11, Enum.GetValues<FieldDataType>().Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Field_Rejects_Blank_Name(string? name) =>
        Assert.Throws<ArgumentException>(() => new FieldDefinition(name!, FieldDataType.String, false, null, null, null, 1));

    [Fact]
    public void Field_Rejects_Invalid_DataType() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDefinition("A", (FieldDataType)99, false, null, null, null, 1));

    [Fact]
    public void Schema_Holds_Name_Type_Fields_And_Copies_List()
    {
        var list = new List<FieldDefinition> { F("A", 1) };
        var s = new SchemaDefinition("N", "D", list);
        list.Add(F("B", 2));
        Assert.Equal("N", s.SchemaName);
        Assert.Equal("D", s.DocumentType);
        Assert.Single(s.Fields);
    }

    [Fact]
    public void Schema_Rejects_Null_And_Blank()
    {
        Assert.Throws<ArgumentNullException>(() => new SchemaDefinition("N", "D", null!));
        Assert.Throws<ArgumentException>(() => new SchemaDefinition("N", "D", new FieldDefinition[] { null! }));
        Assert.Throws<ArgumentException>(() => new SchemaDefinition(" ", "D", Array.Empty<FieldDefinition>()));
        Assert.Throws<ArgumentException>(() => new SchemaDefinition("N", "", Array.Empty<FieldDefinition>()));
    }

    [Fact]
    public void Checks_Valid_Schema_Has_No_Errors() =>
        Assert.Empty(SchemaDefinitionChecks.Check(S(F("A", 1, "^a$"), F("B", 2))));

    [Fact]
    public void Checks_Detect_Duplicate_Names_Case_Insensitive() =>
        Assert.Contains(SchemaDefinitionChecks.Check(S(F("Total", 1), F("total", 2))), e => e.Contains("Duplicate field name"));

    [Fact]
    public void Checks_Detect_Duplicate_DisplayOrder() =>
        Assert.Contains(SchemaDefinitionChecks.Check(S(F("A", 1), F("B", 1))), e => e.Contains("display order"));

    [Fact]
    public void Checks_Detect_Invalid_Regex() =>
        Assert.Contains(SchemaDefinitionChecks.Check(S(F("A", 1, "([unclosed"))), e => e.Contains("Invalid pattern"));

    [Fact]
    public void Json_RoundTrip_Preserves_Schema_And_Uses_Lowercase_Types()
    {
        var s = new SchemaDefinition("Invoice Processing", "Invoice", new[]
        {
            new FieldDefinition("Total", FieldDataType.Currency, true, new[] { "total" }, null, null, 1),
            new FieldDefinition("Cur", FieldDataType.String, false, null, "^[A-Z]{3}$", new[] { "USD" }, 2)
        });
        var json = JsonSerializer.Serialize(s, Json);
        Assert.Contains("\"dataType\":\"currency\"", json);
        Assert.Contains("\"schemaName\"", json);
        var back = JsonSerializer.Deserialize<SchemaDefinition>(json, Json)!;
        Assert.Equal(json, JsonSerializer.Serialize(back, Json));
        Assert.Equal(s.Fields[1].AllowedValues, back.Fields[1].AllowedValues);
    }

    [Fact]
    public void Json_Rejects_Unknown_DataType() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FieldDefinition>(
            "{\"name\":\"A\",\"dataType\":\"bogus\",\"required\":false,\"hints\":[],\"displayOrder\":1}", Json));
}
