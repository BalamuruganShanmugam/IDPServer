using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaFieldMetadataTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("TransactionDate", "Transaction Date")]
    [InlineData("transactionDate", "Transaction Date")]
    [InlineData("GSTNumber", "GST Number")]
    [InlineData("VATAmount", "VAT Amount")]
    [InlineData("OpeningBalance", "Opening Balance")]
    [InlineData("invoice_number", "Invoice Number")]
    [InlineData("TINNumber", "TIN Number")]
    [InlineData("Currency", "Currency")]
    [InlineData("Address2", "Address2")]
    public void Display_Name_Is_Generated_From_The_Field_Name(string name, string expected) =>
        Assert.Equal(expected, SchemaFieldMetadata.DisplayNameFrom(name));

    [Theory]
    [InlineData("TransactionDate", FieldDataType.Date)]
    [InlineData("BirthDate", FieldDataType.Date)]
    [InlineData("ExpiryDate", FieldDataType.Date)]
    [InlineData("TaxAmount", FieldDataType.Currency)]
    [InlineData("OpeningBalance", FieldDataType.Currency)]
    [InlineData("UnitPrice", FieldDataType.Currency)]
    [InlineData("ShippingCost", FieldDataType.Currency)]
    [InlineData("GrandTotal", FieldDataType.Currency)]
    [InlineData("LineCount", FieldDataType.Number)]
    [InlineData("Quantity", FieldDataType.Number)]
    [InlineData("TaxRate", FieldDataType.Number)]
    [InlineData("DiscountPercentage", FieldDataType.Number)]
    [InlineData("RiskScore", FieldDataType.Number)]
    [InlineData("IsActive", FieldDataType.Boolean)]
    [InlineData("HasSignature", FieldDataType.Boolean)]
    [InlineData("CanRenew", FieldDataType.Boolean)]
    [InlineData("ReviewFlag", FieldDataType.Boolean)]
    [InlineData("BillingAddress", FieldDataType.Address)]
    [InlineData("Address", FieldDataType.Address)]
    [InlineData("LineItems", FieldDataType.Table)]
    [InlineData("Transactions", FieldDataType.Table)]
    [InlineData("Entries", FieldDataType.Table)]
    [InlineData("InvoiceNumber", FieldDataType.String)]
    [InlineData("VendorName", FieldDataType.String)]
    [InlineData("Issuer", FieldDataType.String)]
    [InlineData("Island", FieldDataType.String)]
    public void Type_Is_Inferred_From_The_Field_Name(string name, FieldDataType expected) =>
        Assert.Equal(expected, SchemaFieldMetadata.InferType(name));

    [Fact]
    public void Explicit_Type_Is_Never_Overwritten_By_Inference()
    {
        var f = new FieldDefinition("TaxAmount", FieldDataType.String, false, null, null, null, 1);
        Assert.Equal(FieldDataType.String, f.DataType);
    }

    [Fact]
    public void Explicit_Display_Name_Is_Kept_And_Blank_Is_Generated()
    {
        Assert.Equal("Tax", new FieldDefinition("TaxAmount", FieldDataType.Currency, false, null, null, null, 1, "Tax").DisplayName);
        Assert.Equal("Tax Amount", new FieldDefinition("TaxAmount", FieldDataType.Currency, false, null, null, null, 1, "  ").DisplayName);
        Assert.Equal("Tax Amount", new FieldDefinition("TaxAmount", FieldDataType.Currency, false, null, null, null, 1).DisplayName);
    }

    [Fact]
    public void Old_Json_Without_DisplayName_Or_Type_Loads_With_Both_Filled_And_Explicit_Values_Survive()
    {
        var json = SchemaFieldMetadata.FillMissingDataTypes("""
            {"schemaName":"S","documentType":"D","fields":[
              {"name":"TransactionDate","displayName":"","dataType":"","required":true,"displayOrder":1},
              {"name":"OpeningBalance","dataType":"string","required":false,"displayOrder":2},
              {"name":"GSTNumber","displayName":"Tax Id","dataType":null,"displayOrder":3},
              {"name":"Notes","required":false,"displayOrder":4}]}
            """);
        var s = JsonSerializer.Deserialize<SchemaDefinition>(json, Web)!;
        var f = s.Fields.ToDictionary(x => x.Name);
        Assert.Equal(("Transaction Date", FieldDataType.Date), (f["TransactionDate"].DisplayName, f["TransactionDate"].DataType));
        Assert.Equal(("Opening Balance", FieldDataType.String), (f["OpeningBalance"].DisplayName, f["OpeningBalance"].DataType));   // explicit string kept
        Assert.Equal(("Tax Id", FieldDataType.String), (f["GSTNumber"].DisplayName, f["GSTNumber"].DataType));
        Assert.Equal(("Notes", FieldDataType.String), (f["Notes"].DisplayName, f["Notes"].DataType));
    }

    [Fact]
    public void Display_Name_Round_Trips_Through_Json()
    {
        var s = new SchemaDefinition("S", "D", [new FieldDefinition("TaxAmount", FieldDataType.Currency, true, null, null, null, 1, "Tax")]);
        var back = JsonSerializer.Deserialize<SchemaDefinition>(JsonSerializer.Serialize(s, Web), Web)!;
        Assert.Equal("Tax", back.Fields[0].DisplayName);
        Assert.Equal(s, back);
    }

    [Fact]
    public void Display_Name_Over_100_Characters_Is_Reported()
    {
        var s = new SchemaDefinition("S", "D", [new FieldDefinition("A", FieldDataType.String, false, null, null, null, 1, new string('x', 101))]);
        Assert.Contains("exceeds 100", Assert.Single(SchemaFieldMetadata.Check(s)));
    }

    [Fact]
    public void Generated_Name_Never_Exceeds_The_Limit() =>
        Assert.True(SchemaFieldMetadata.DisplayNameFrom(string.Concat(Enumerable.Repeat("Word", 60))).Length <= 100);

    [Fact]
    public void System_Packages_Have_No_Blank_Labels_And_Inferred_Types()
    {
        var lib = new SystemSchemaPackageLibrary();
        var all = lib.GetAll().SelectMany(p => p.Schema.Fields).ToList();
        Assert.All(all, f => Assert.False(string.IsNullOrWhiteSpace(f.DisplayName)));

        var bank = lib.FindByDocumentType("Bank Statement")!.Schema.Fields.ToDictionary(f => f.Name);
        Assert.Equal("Opening Balance", bank["OpeningBalance"].DisplayName);
        Assert.Equal(FieldDataType.Currency, bank["OpeningBalance"].DataType);
        // Transaction values are columns of the Transactions table (FR-7D.1), not top-level fields.
        Assert.False(bank.ContainsKey("TransactionDate"));
        var columns = bank["Transactions"].Children.ToDictionary(c => c.Name);
        Assert.Equal(FieldDataType.Date, columns["Date"].DataType);
        Assert.Equal(FieldDataType.Currency, columns["Amount"].DataType);

        var inv = lib.FindByDocumentType("Invoice")!.Schema.Fields.ToDictionary(f => f.Name);
        Assert.Equal(FieldDataType.Currency, inv["TaxAmount"].DataType);
        Assert.Equal(FieldDataType.Date, inv["DueDate"].DataType);
    }
}
