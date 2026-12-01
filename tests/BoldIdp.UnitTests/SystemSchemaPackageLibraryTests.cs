using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SystemSchemaPackageLibraryTests
{
    private static readonly ISchemaPackageSource Lib = new SystemSchemaPackageLibrary();

    public static TheoryData<string, string, string, string, string, double> Rows => new()
    {
        { "Invoice Processing", "Invoice", "InvoiceNumber,InvoiceDate,VendorName,VendorAddress,PurchaseOrderNumber,Currency,SubtotalAmount,TaxAmount,TotalAmount,PaymentTerms,DueDate,LineItems,BillToName,BillToAddress,ShipToAddress,DiscountAmount", "invoice|invoice number|amount due|bill to|payment terms|vendor", "InvoiceNumber,InvoiceDate,VendorName,TotalAmount", 0.70 },
        { "Purchase Orders", "Purchase Order", "PONumber,PODate,SupplierName,BuyerName,DeliveryDate,Currency,TotalAmount,LineItems,BuyerAddress,SupplierAddress,ShipToAddress,PaymentTerms,SubtotalAmount,TaxAmount", "purchase order|po number|supplier|buyer|delivery date", "PONumber,SupplierName,TotalAmount", 0.70 },
        { "Bank Statements", "Bank Statement", "AccountNumber,AccountName,StatementPeriod,OpeningBalance,ClosingBalance,Transactions,BankName,AccountHolderAddress,Currency,StatementStartDate,StatementEndDate", "statement|account|opening balance|closing balance|transaction", "AccountNumber,ClosingBalance", 0.70 },
        { "Receipt Processing", "Receipt", "MerchantName,ReceiptDate,ReceiptNumber,TaxAmount,TotalAmount,PaymentMethod,LineItems,MerchantAddress,Currency,SubtotalAmount,TipAmount", "receipt|merchant|payment method|total|tax", "MerchantName,TotalAmount", 0.70 },
        { "Tax Processing", "Tax Document", "TaxpayerName,TINNumber,TaxYear,TaxAmount,FilingDate,TaxpayerAddress,TaxAuthority,TotalIncome,TaxableIncome,TaxPaid,TaxRefund,FormType", "tax|tin|tax year|assessment|return", "TaxpayerName,TaxYear", 0.70 },
        { "Identity Documents", "ID Card", "FullName,DateOfBirth,DocumentNumber,Nationality,IssueDate,ExpiryDate,Address,Gender,IssuingAuthority,IsExpired", "identity|date of birth|nationality|card number", "FullName,DocumentNumber", 0.70 },
        { "Passport Processing", "Passport", "PassportNumber,FullName,Nationality,DateOfBirth,IssueDate,ExpiryDate,PlaceOfBirth,Gender,IssuingCountry,IssuingAuthority,MRZLine1,MRZLine2", "passport|nationality|country code|passport number", "PassportNumber,FullName", 0.70 },
        { "Document Classifier", "Unknown", "DetectedType,ClassificationConfidence,ClassificationNotes,ConfidenceScore,MatchedSchema", "", "DetectedType", 0.50 }
    };

    [Fact]
    public void Has_Exactly_Eight_Packages_With_Unique_Ids()
    {
        var all = Lib.GetAll();
        Assert.Equal(8, all.Count);
        Assert.Equal(8, all.Select(p => p.PackageId.Value).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Package_Matches_FR7O_Row(string schema, string type, string fields, string keywords, string required, double threshold)
    {
        var p = Lib.FindBySchemaName(schema)!;
        Assert.Same(p, Lib.FindByDocumentType(type));
        Assert.Equal(type, p.DocumentType);
        Assert.Equal(type, p.Schema.DocumentType);
        Assert.Equal(fields.Split(','), p.Schema.Fields.Select(f => f.Name));
        Assert.Equal(Enumerable.Range(1, p.Schema.Fields.Count), p.Schema.Fields.Select(f => f.DisplayOrder));
        Assert.Equal(required.Split(','), p.Schema.Fields.Where(f => f.Required).Select(f => f.Name));
        Assert.Equal(keywords.Length == 0 ? [] : keywords.Split('|'), p.Classifier.Keywords.Select(k => k.Term));
        Assert.Equal(threshold, p.Classifier.Threshold);
        Assert.False(p.Classifier.LlmEscalation.Enabled);
    }

    [Fact]
    public void Document_Classifier_Has_No_Keywords_And_Threshold_Half()
    {
        var p = Lib.FindBySchemaName("Document Classifier")!;
        Assert.Empty(p.Classifier.Keywords);
        Assert.Equal(0.50, p.Classifier.Threshold);
    }

    [Theory]
    [InlineData("ID Card", "Identity Documents")]
    [InlineData("Tax Document", "Tax Processing")]
    [InlineData("Passport", "Passport Processing")]
    [InlineData("id card", "Identity Documents")]
    public void Type_Maps_To_Schema(string type, string schema) =>
        Assert.Equal(schema, Lib.FindByDocumentType(type)!.SchemaName);

    [Fact]
    public void Unknown_Lookups_Return_Null()
    {
        Assert.Null(Lib.FindByDocumentType("Contract"));
        Assert.Null(Lib.FindBySchemaName("nope"));
    }

    [Fact]
    public void Metadata_Is_System_1_0_1_0_0_Enabled()
    {
        foreach (var p in Lib.GetAll())
        {
            Assert.Equal(SchemaSource.System, p.SchemaSource);
            Assert.Equal("1.0", p.SchemaVersion.Value);
            Assert.Equal("1.0.0", p.PackageVersion.Value);
            Assert.True(p.Enabled);
        }
    }

    [Fact]
    public void Predefined_Fields_Have_Proper_Non_String_Types()
    {
        FieldDataType T(string type, string f) => Lib.FindByDocumentType(type)!.Schema.Fields.Single(x => x.Name == f).DataType;
        Assert.Equal(FieldDataType.Table, T("Invoice", "LineItems"));
        Assert.Equal(FieldDataType.Address, T("Invoice", "BillToAddress"));
        Assert.Equal(FieldDataType.Currency, T("Invoice", "DiscountAmount"));
        Assert.Equal(FieldDataType.Table, T("Bank Statement", "Transactions"));
        Assert.Equal(FieldDataType.String, T("Bank Statement", "StatementPeriod"));
        Assert.Equal(FieldDataType.Date, T("Bank Statement", "StatementStartDate"));
        Assert.Equal(FieldDataType.Currency, T("Bank Statement", "OpeningBalance"));
        Assert.Equal(FieldDataType.Currency, T("Tax Document", "TaxRefund"));
        Assert.Equal(FieldDataType.Currency, T("Receipt", "TipAmount"));
        Assert.Equal(FieldDataType.Boolean, T("ID Card", "IsExpired"));
        Assert.Equal(FieldDataType.Address, T("ID Card", "Address"));
        Assert.Equal(FieldDataType.Decimal, T("Unknown", "ConfidenceScore"));
    }

    [Fact]
    public void Field_Types_Follow_Spec()
    {
        var inv = Lib.FindByDocumentType("Invoice")!.Schema.Fields.ToDictionary(f => f.Name);
        Assert.Equal(FieldDataType.Date, inv["InvoiceDate"].DataType);
        Assert.Equal(FieldDataType.Currency, inv["TotalAmount"].DataType);
        Assert.Equal(FieldDataType.String, inv["Currency"].DataType);
        Assert.Equal("^[A-Z]{3}$", inv["Currency"].Pattern);
        Assert.Equal(FieldDataType.Integer, Lib.FindByDocumentType("Tax Document")!.Schema.Fields.Single(f => f.Name == "TaxYear").DataType);
        Assert.Equal(FieldDataType.Decimal, Lib.FindByDocumentType("Unknown")!.Schema.Fields.Single(f => f.Name == "ClassificationConfidence").DataType);
    }

    [Fact]
    public void Weak_Keywords_Cannot_Pass_Threshold_Alone()
    {
        string[] weak = ["tax", "tin", "return", "total", "account", "statement"];
        foreach (var p in Lib.GetAll())
            foreach (var k in p.Classifier.Keywords.Where(k => weak.Contains(k.Term)))
                Assert.True(k.Weight < p.Classifier.Threshold, $"{p.SchemaName}/{k.Term}");
    }

    [Fact]
    public void Invoice_Has_SAP_Example_And_Four_Placeholder_Destinations()
    {
        var m = Lib.FindByDocumentType("Invoice")!.Mappings.ToDictionary(x => x.Destination);
        Assert.Equal(5, m.Count);
        Assert.DoesNotContain(MappingDestination.Custom, m.Keys);
        var sap = m[MappingDestination.SAP].Entries;
        Assert.All(sap, e => Assert.False(e.Placeholder));
        Assert.Equal(["REF_DOC_NO", "VENDOR", "DOC_DATE", "AMOUNT"], sap.Select(e => e.TargetField));
        Assert.Equal(MappingTransform.DateIso, sap[2].Transform);
        Assert.Equal(MappingTransform.Currency, sap[3].Transform);
        foreach (var d in new[] { MappingDestination.Dynamics365, MappingDestination.Oracle, MappingDestination.NetSuite, MappingDestination.Salesforce })
            Assert.All(m[d].Entries, e => Assert.True(e.Placeholder));
    }

    [Fact]
    public void Other_Packages_Have_Only_Placeholder_Mappings()
    {
        foreach (var p in Lib.GetAll().Where(p => p.DocumentType != "Invoice"))
        {
            Assert.Equal(5, p.Mappings.Count);
            Assert.All(p.Mappings.SelectMany(m => m.Entries), e => Assert.True(e.Placeholder));
        }
    }

    [Fact]
    public void Each_Package_Has_Placeholder_Test_And_Readme()
    {
        foreach (var p in Lib.GetAll())
        {
            var t = Assert.Single(p.Tests);
            Assert.Equal(p.DocumentType, t.ExpectedClassification);
            Assert.Equal(p.SchemaName, t.ExpectedSchema);
            Assert.Equal(p.Schema.Fields.Where(f => f.Required).Select(f => f.Name), t.ExpectedFields);
            Assert.NotNull(t.ExpectedJson);
            Assert.Contains(p.SchemaName, p.Documentation.SchemaDescription);
            Assert.Contains(p.DocumentType, p.Documentation.SchemaDescription);
            Assert.Contains("placeholder", p.Documentation.ErpNotes);
            Assert.Contains("limitations", p.Documentation.KnownIssues);
        }
    }

    [Fact]
    public void Every_System_Table_Has_Typed_Columns()
    {
        string[] Columns(string type, string table) => Lib.FindByDocumentType(type)!.Schema.Fields.Single(x => x.Name == table).Children.Select(c => c.Name).ToArray();
        Assert.Equal(["ItemCode", "Description", "Quantity", "UnitPrice", "Amount"], Columns("Invoice", "LineItems"));
        Assert.Equal(["ItemCode", "Description", "Quantity", "UnitPrice", "Amount"], Columns("Purchase Order", "LineItems"));
        Assert.Equal(["Description", "Quantity", "UnitPrice", "Amount"], Columns("Receipt", "LineItems"));
        Assert.Equal(["Date", "Description", "Amount", "Balance"], Columns("Bank Statement", "Transactions"));
        foreach (var p in Lib.GetAll())
            foreach (var table in p.Schema.Fields.Where(f => f.DataType == FieldDataType.Table))
            {
                Assert.NotEmpty(table.Children);
                Assert.False(table.MultipleItems);
            }
    }

    [Fact]
    public void Every_Package_Is_Internally_Consistent()
    {
        foreach (var p in Lib.GetAll())
        {
            Assert.Empty(SchemaDefinitionChecks.Check(p.Schema));
            // The fallback "Unknown" package intentionally has no signals so it can never win a match.
            if (p.DocumentType != "Unknown") Assert.Empty(ClassifierDefinitionChecks.Check(p.Classifier));
            Assert.Equal(p.SchemaName, p.Schema.SchemaName);
            foreach (var m in p.Mappings) Assert.Empty(MappingDefinitionChecks.CheckSchemaReferences(m, p.Schema));
            foreach (var t in p.Tests) Assert.Empty(TestDefinitionChecks.CheckReferences(t, p));
            Assert.Equal(p.Documentation, SchemaDocumentation.FromMarkdown(p.Documentation.ToMarkdown()));
        }
    }

    [Fact]
    public void Test_Json_Is_Valid_Json_And_Packages_Serialize()
    {
        foreach (var p in Lib.GetAll())
        {
            using var doc = JsonDocument.Parse(p.Tests[0].ExpectedJson!);
            Assert.Equal(p.Schema.Fields.Count, doc.RootElement.EnumerateObject().Count());
            var json = JsonSerializer.Serialize(p.Schema, JsonSerializerOptions.Web);
            Assert.Equal(p.Schema.Fields.Count, JsonSerializer.Deserialize<SchemaDefinition>(json, JsonSerializerOptions.Web)!.Fields.Count);
        }
    }

    [Fact]
    public void Library_Is_Stable_And_Exposes_No_Mutation_Api()
    {
        Assert.Same(Lib.GetAll()[0], new SystemSchemaPackageLibrary().GetAll()[0]);
        var banned = new[] { "Add", "Insert", "Update", "Delete", "Remove", "Patch", "Replace", "Import", "Export", "Save", "Set" };
        var names = typeof(ISchemaPackageSource).GetMethods().Select(m => m.Name)
            .Concat(typeof(SystemSchemaPackageLibrary).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(m => m.Name));
        Assert.DoesNotContain(names, n => banned.Any(b => n.StartsWith(b, StringComparison.Ordinal)));
        Assert.DoesNotContain(typeof(SystemSchemaPackageLibrary).GetProperties(), p => p.CanWrite);
    }
}
