using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ValidationRuleDefinitionChecksTests
{
    [Fact]
    public void Check_Returns_Error_For_Unknown_Field()
    {
        var rule = new ValidationRuleDefinition(
            "rule1",
            "Rule 1",
            null,
            "MissingField",
            ValidationRuleType.Required,
            new Dictionary<string, JsonElement>(),
            null,
            true,
            ValidationSeverity.Error);

        var errors = ValidationRuleDefinitionChecks.Check(rule, [new FieldDefinition("InvoiceNumber", FieldDataType.String, true, null, null, null, 1)]);

        Assert.Contains(errors, x => x.Contains("unknown field", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Check_Validates_Range_Parameters()
    {
        var parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"min\": 10, \"max\": 5}")!;
        var rule = new ValidationRuleDefinition(
            "rule2",
            "Rule 2",
            null,
            "InvoiceNumber",
            ValidationRuleType.Range,
            parameters,
            null,
            true,
            ValidationSeverity.Error);

        var errors = ValidationRuleDefinitionChecks.Check(rule, [new FieldDefinition("InvoiceNumber", FieldDataType.Number, true, null, null, null, 1)]);

        Assert.Contains(errors, x => x.Contains("min <= max", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Check_Validates_CrossField_DependentFieldName()
    {
        var parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"dependentFieldName\":\"TotalAmount\",\"operator\":\">=\"}")!;
        var rule = new ValidationRuleDefinition(
            "rule3",
            "Rule 3",
            null,
            "InvoiceNumber",
            ValidationRuleType.CrossField,
            parameters,
            null,
            true,
            ValidationSeverity.Error);

        var errors = ValidationRuleDefinitionChecks.Check(rule, [new FieldDefinition("InvoiceNumber", FieldDataType.String, true, null, null, null, 1)]);

        Assert.Contains(errors, x => x.Contains("dependent field", StringComparison.OrdinalIgnoreCase));
    }
}
