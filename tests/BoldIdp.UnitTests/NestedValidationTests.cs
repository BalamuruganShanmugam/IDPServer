using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>FR-7D.6: validation rules and export mappings on nested schema fields, as in ABBYY Vantage.</summary>
public sealed class NestedValidationTests
{
    private static FieldDefinition Leaf(string name, int order, FieldDataType type = FieldDataType.String) => new(name, type, false, null, order);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1),
        Leaf("SubtotalAmount", 2, FieldDataType.Number),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, 3, children: [Leaf("Description", 1), Leaf("Amount", 2, FieldDataType.Number)]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, 4, children: [Leaf("Iban", 1)]),
        new FieldDefinition("Accounts", FieldDataType.Object, false, null, 5, children: [Leaf("AccountNumber", 1)]),
    ]);

    private static ValidationRuleDefinition Rule(string field, ValidationRuleType type, object? parameters = null) =>
        new($"r{Guid.NewGuid():N}", "rule", null, field, type,
            parameters is null ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(parameters)), null);

    private static ValidationFieldInput F(string name, string value) => new(name, value, 0.99m);

    private static readonly ValidationFieldInput[] Lines =
    [
        F("Invoice Number", "INV-1"), F("Subtotal Amount", "10"),
        F("Description", "Pen"), F("Amount", "3"), F("Description", ""), F("Amount", "x7"),
    ];

    [Fact]
    public void A_Rule_On_A_Table_Column_Runs_For_Each_Row_And_Names_The_Row()
    {
        var v = ValidationRuleEngine.Evaluate([Rule("LineItems.Description", ValidationRuleType.Required)], Lines, Schema);
        var only = Assert.Single(v);
        Assert.Equal(("LineItems.Description", (int?)2, "required"), (only.SchemaPath, only.RowIndex, only.Code));
        Assert.Contains("row 2", only.Message);
    }

    [Fact]
    public void A_Required_Column_Of_An_Empty_Table_Has_No_Rows_To_Fail() =>
        Assert.Empty(ValidationRuleEngine.Evaluate([Rule("LineItems.Description", ValidationRuleType.Required)], [F("Invoice Number", "INV-1")], Schema));

    [Fact]
    public void A_Top_Level_Rule_Matches_By_Path_Despite_A_Different_Extracted_Name()
    {
        var v = ValidationRuleEngine.Evaluate([Rule("InvoiceNumber", ValidationRuleType.Pattern, new { pattern = "^X" })], Lines, Schema);
        Assert.Equal(("Invoice Number", "InvoiceNumber", (int?)null), (v.Single().FieldName, v.Single().SchemaPath, v.Single().RowIndex));
    }

    [Fact]
    public void A_Group_Member_Rule_Uses_Its_Dotted_Path() =>
        Assert.Single(ValidationRuleEngine.Evaluate([Rule("Payment.Iban", ValidationRuleType.Required)], Lines, Schema), x => x.SchemaPath == "Payment.Iban");

    [Fact]
    public void Column_Total_Compares_The_Column_With_The_Total_Field_As_In_Abbyy()
    {
        var rule = Rule("LineItems.Amount", ValidationRuleType.ColumnSum, new { totalField = "SubtotalAmount" });
        var ok = new[] { F("Subtotal Amount", "10"), F("Amount", "3"), F("Amount", "7") };
        Assert.Empty(ValidationRuleEngine.Evaluate([rule], ok, Schema));

        var off = new[] { F("Subtotal Amount", "12"), F("Amount", "3"), F("Amount", "7") };
        var v = Assert.Single(ValidationRuleEngine.Evaluate([rule], off, Schema));
        Assert.Equal(("columnSum", "SubtotalAmount", "Subtotal Amount"), (v.Code, v.SchemaPath, v.FieldName));
        Assert.Contains("adds up to 10", v.Message);

        var withinTolerance = new[] { F("Subtotal Amount", "10.005"), F("Amount", "3"), F("Amount", "7") };
        Assert.Empty(ValidationRuleEngine.Evaluate([rule], withinTolerance, Schema));
    }

    [Fact]
    public void Column_Total_Reports_A_Cell_That_Is_Not_A_Number()
    {
        var v = ValidationRuleEngine.Evaluate([Rule("LineItems.Amount", ValidationRuleType.ColumnSum, new { totalField = "SubtotalAmount" })], Lines, Schema);
        Assert.Contains(v, x => x is { Code: "number", RowIndex: 2 });
        Assert.Contains(v, x => x.Code == "columnSum"); // 3 does not equal 10
    }

    [Fact]
    public void Without_A_Schema_Rules_Still_Match_By_Name() =>
        Assert.Single(ValidationRuleEngine.Evaluate([Rule("InvoiceNumber", ValidationRuleType.Pattern, new { pattern = "^X" })], Lines));

    [Fact]
    public void Rule_Checks_Accept_Paths_And_Check_Column_Totals()
    {
        Assert.Empty(ValidationRuleDefinitionChecks.Check(Rule("LineItems.Amount", ValidationRuleType.Required), Schema.Fields));
        Assert.Empty(ValidationRuleDefinitionChecks.Check(Rule("LineItems.Amount", ValidationRuleType.ColumnSum, new { totalField = "SubtotalAmount" }), Schema.Fields));
        Assert.Contains(ValidationRuleDefinitionChecks.Check(Rule("InvoiceNumber", ValidationRuleType.ColumnSum, new { totalField = "SubtotalAmount" }), Schema.Fields),
            e => e.Contains("must target a table column"));
        Assert.Contains(ValidationRuleDefinitionChecks.Check(Rule("LineItems.Amount", ValidationRuleType.ColumnSum, new { totalField = "LineItems.Amount" }), Schema.Fields),
            e => e.Contains("single-value field"));
        Assert.Contains(ValidationRuleDefinitionChecks.Check(Rule("LineItems.Nope", ValidationRuleType.Required), Schema.Fields), e => e.Contains("unknown field"));
    }

    [Fact]
    public void Client_Rows_Name_Nested_Fields_And_Round_Trip_A_Column_Total()
    {
        var stored = ClientValidationTranslator.ToStored(
            [new ClientValidationRuleDto("LineItems.Amount", true, "Number", "0,", 80, "SubtotalAmount"), new ClientValidationRuleDto("Payment.Iban", true, "None", null, null)],
            [], Schema);
        Assert.Contains(stored, r => r is { FieldName: "LineItems.Amount", RuleType: ValidationRuleType.ColumnSum });
        Assert.All(stored, r => Assert.DoesNotContain(".", r.Id));
        var back = ClientValidationTranslator.ToClient(stored, ReviewSettingsDefinition.Default).Rules!;
        Assert.Equal("SubtotalAmount", back.Single(r => r.FieldName == "LineItems.Amount" && r.Required == true).TotalField);
    }

    [Fact]
    public void Mappings_Can_Name_Top_Level_Fields_And_Group_Members_But_Not_Columns()
    {
        Assert.Equal(["InvoiceNumber", "SubtotalAmount", "LineItems", "Payment", "Payment.Iban", "Accounts", "Accounts.AccountNumber"], MappingDefinitionChecks.MappableFields(Schema));
        var mapping = new MappingDefinition(MappingDestination.CustomApi,
            [new MappingEntryDefinition("LineItems", "lines"), new MappingEntryDefinition("Payment.Iban", "iban"), new MappingEntryDefinition("LineItems.Amount", "amount")],
            new ApiConfigurationDefinition("https://example.com/api"));
        Assert.Equal(["Unknown schema field in mapping: LineItems.Amount"], MappingDefinitionChecks.CheckSchemaReferences(mapping, Schema));
    }

    private static readonly SchemaDefinition PricedSchema = new("Invoice Processing", "Invoice",
    [
        new FieldDefinition("LineItems", FieldDataType.Table, true, null, 1,
            children: [Leaf("Qty", 1, FieldDataType.Number), Leaf("Price", 2, FieldDataType.Number), Leaf("Total", 3, FieldDataType.Number)]),
    ]);

    private static readonly ValidationFieldInput[] PricedRows =
    [
        F("Qty", "2"), F("Price", "5"), F("Total", "10"),
        F("Qty", "3"), F("Price", "4"), F("Total", "13"),
    ];

    [Fact]
    public void A_Required_Table_With_No_Rows_Fails()
    {
        var v = Assert.Single(ValidationRuleEngine.Evaluate([], [F("Invoice Number", "INV-1")], PricedSchema));
        Assert.Equal(("requiredTable", "LineItems", (int?)null), (v.Code, v.SchemaPath, v.RowIndex));
        Assert.Empty(ValidationRuleEngine.Evaluate([], PricedRows, PricedSchema));
    }

    [Fact]
    public void Row_Formula_Flags_The_Row_Where_Quantity_Times_Price_Is_Not_Total()
    {
        var rule = Rule("LineItems", ValidationRuleType.Custom, new { kind = "rowFormula", left = new[] { "Qty", "Price" }, @operator = "*", result = "Total" });
        var v = Assert.Single(ValidationRuleEngine.Evaluate([rule], PricedRows, PricedSchema));
        Assert.Equal(("rowFormula", "LineItems.Total", (int?)2), (v.Code, v.SchemaPath, v.RowIndex));
    }

    [Fact]
    public void Row_Count_Rules_Check_The_Number_Of_Rows()
    {
        var min = Rule("LineItems", ValidationRuleType.Custom, new { kind = "minRows", value = 3 });
        var max = Rule("LineItems", ValidationRuleType.Custom, new { kind = "maxRows", value = 1 });
        Assert.Equal(["minRows", "maxRows"], ValidationRuleEngine.Evaluate([min, max], PricedRows, PricedSchema).Select(x => x.Code));
    }
}
