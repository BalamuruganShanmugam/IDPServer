using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class MappingDefinitionTests
{
    private static MappingDefinition Full() => new(MappingDestination.SAP, new[]
    {
        new MappingEntryDefinition("InvoiceDate", "BLDAT", MappingTransform.DateIso),
        new MappingEntryDefinition("VendorName", "LIFNR", placeholder: true)
    });

    private static SchemaDefinition Schema() => new("Invoice Processing", "Invoice", new[]
    {
        new FieldDefinition("InvoiceDate", FieldDataType.Date, true, null, null, null, 1),
        new FieldDefinition("VendorName", FieldDataType.String, true, null, null, null, 2)
    });

    [Fact]
    public void Holds_Destination_And_Entries()
    {
        var m = Full();
        Assert.Equal(MappingDestination.SAP, m.Destination);
        Assert.Equal(2, m.Entries.Count);
        Assert.Equal("BLDAT", m.Entries[0].TargetField);
        Assert.Equal(MappingTransform.DateIso, m.Entries[0].Transform);
        Assert.False(m.Entries[0].Placeholder);
        Assert.Equal(MappingTransform.None, m.Entries[1].Transform);
        Assert.True(m.Entries[1].Placeholder);
    }

    [Fact]
    public void All_Destinations_And_Transforms_Are_Representable()
    {
        Assert.Equal(new[] { "SAP", "Dynamics365", "NetSuite", "Oracle", "Salesforce", "Custom", "CustomApi" }, Enum.GetNames<MappingDestination>());
        Assert.Equal(12, Enum.GetValues<MappingTransform>().Length);
    }

    [Fact]
    public void Empty_Entries_Are_Allowed() =>
        Assert.Empty(new MappingDefinition(MappingDestination.Custom, Array.Empty<MappingEntryDefinition>()).Entries);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Blank_Schema_Or_Target_Field_Is_Rejected(string? v)
    {
        Assert.ThrowsAny<ArgumentException>(() => new MappingEntryDefinition(v!, "T"));
        Assert.ThrowsAny<ArgumentException>(() => new MappingEntryDefinition("S", v!));
    }

    [Fact]
    public void Invalid_Enums_And_Null_Entries_Are_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MappingEntryDefinition("S", "T", (MappingTransform)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MappingDefinition((MappingDestination)99, Array.Empty<MappingEntryDefinition>()));
        Assert.Throws<ArgumentNullException>(() => new MappingDefinition(MappingDestination.SAP, null!));
        Assert.Throws<ArgumentException>(() => new MappingDefinition(MappingDestination.SAP, new MappingEntryDefinition[] { null! }));
    }

    [Fact]
    public void Entries_Are_Copied()
    {
        var list = new List<MappingEntryDefinition> { new("S", "T") };
        var m = new MappingDefinition(MappingDestination.SAP, list);
        list.Clear();
        Assert.Single(m.Entries);
    }

    [Fact]
    public void Known_Schema_Fields_Pass_Case_Insensitively()
    {
        var m = new MappingDefinition(MappingDestination.SAP, new[] { new MappingEntryDefinition("invoicedate", "X") });
        Assert.Empty(MappingDefinitionChecks.CheckSchemaReferences(m, Schema()));
        Assert.Empty(MappingDefinitionChecks.CheckSchemaReferences(Full(), Schema()));
    }

    [Fact]
    public void Unknown_Schema_Field_Is_Detected()
    {
        var m = new MappingDefinition(MappingDestination.SAP, new[] { new MappingEntryDefinition("Missing", "X") });
        var errors = MappingDefinitionChecks.CheckSchemaReferences(m, Schema());
        Assert.Contains("Missing", Assert.Single(errors));
    }

    [Fact]
    public void Json_RoundTrip_Preserves_Contract()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(Full(), o);
        Assert.Contains("\"destination\":\"SAP\"", json);
        Assert.Contains("\"transform\":\"dateISO\"", json);
        var back = JsonSerializer.Deserialize<MappingDefinition>(json, o)!;
        Assert.Equal(Full().Destination, back.Destination);
        Assert.Equal(Full().Entries, back.Entries);
    }

    [Fact]
    public void Unknown_Destination_Is_Rejected_On_Deserialize() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MappingDefinition>(
            "{\"destination\":\"Nope\",\"entries\":[]}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    [Fact]
    public void Package_Owns_Mapping()
    {
        var m = Full();
        var p = new SchemaPackage(
            new PackageMetadata(new PackageId("p"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
            "Invoice", "Invoice Processing", Schema(),
            new ClassifierDefinition(Array.Empty<KeywordDefinition>(), Array.Empty<string>(), Array.Empty<string>(), 0.7, Array.Empty<ConfidenceRuleDefinition>(), new LlmEscalationDefinition(false, 0.0, null)),
            new SchemaDocumentation(), new[] { m }, Array.Empty<TestDefinition>());
        Assert.Same(m, Assert.Single(p.Mappings));
    }
}
