using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class MappingDefinitionChecksTests
{
    [Fact]
    public void Check_Returns_Error_When_TargetField_Name_Is_Invalid()
    {
        var mapping = new MappingDefinition(
            MappingDestination.SAP,
            [new MappingEntryDefinition("InvoiceNumber", "invalid target", MappingTransform.None, false)]);

        var errors = MappingDefinitionChecks.Check(mapping);

        Assert.Contains(errors, e => e.Contains("not valid", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Check_Returns_Error_When_Condition_Has_Unsupported_Characters()
    {
        var mapping = new MappingDefinition(
            MappingDestination.SAP,
            [new MappingEntryDefinition("InvoiceNumber", "Invoice_Number", MappingTransform.None, false, condition: "DROP TABLE;")]);

        var errors = MappingDefinitionChecks.Check(mapping);

        Assert.Contains(errors, e => e.Contains("unsupported characters", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CheckSchemaReferences_Is_Case_Insensitive_And_Passes_Existing_Field()
    {
        var schema = new SchemaDefinition(
            "Invoice",
            "Invoice",
            [new FieldDefinition("InvoiceNumber", FieldDataType.String, true, null, null, null, 1)]);

        var mapping = new MappingDefinition(
            MappingDestination.SAP,
            [new MappingEntryDefinition("invoicenumber", "Invoice_Number")]);

        var errors = MappingDefinitionChecks.CheckSchemaReferences(mapping, schema);

        Assert.Empty(errors);
    }
}
