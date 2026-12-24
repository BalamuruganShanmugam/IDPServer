using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Xunit;
using Label = BoldIdp.Application.Extraction.SchemaFieldMatcher.Label;

namespace BoldIdp.UnitTests;

/// <summary>REQ-3 (FR-7D.8): document labels matched to schema fields by field name, then by the comma-separated description.</summary>
public sealed class SchemaFieldMatcherTests
{
    private static FieldDefinition Leaf(string name, int order, string? description = null, string? displayName = null) =>
        new(name, FieldDataType.String, false, description is null ? null : [description], order, displayName);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1, "Inv #, Bill No"),
        Leaf("BillToName", 2, displayName: "Bill To Name"),
        Leaf("Description", 3),
        Leaf("Reference", 4, "Ref, Bill No"),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, 5,
            children: [Leaf("Description", 1), Leaf("Quantity", 2), Leaf("Amount", 3, "Line Total")]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, 6, children: [Leaf("Iban", 1, "Account No")]),
    ]);

    private static IReadOnlyList<string?> Match(params Label[] labels) => SchemaFieldMatcher.Match(labels, Schema).Paths;

    [Fact]
    public void The_Field_Name_Matches_Ignoring_Case_Spaces_And_Abbreviations() =>
        Assert.Equal(["InvoiceNumber", "InvoiceNumber", "InvoiceNumber"], Match(new("Invoice Number", null), new("INVOICE NO.", null), new("invoice num:", null)));

    [Fact]
    public void A_Description_Part_Matches_Only_When_No_Field_Name_Does()
    {
        Assert.Equal(["InvoiceNumber", "Payment.Iban"], Match(new("Inv #", null), new("Account No", null)));
        // "Description" is a field name, so a description part elsewhere never competes with it.
        Assert.Equal(["Description"], Match(new Label("Description", null)));
    }

    [Fact]
    public void A_Field_Name_Beats_Another_Fields_Description()
    {
        // "Reference" is a field name; it is also listed in the description of Notes. The field name wins.
        var schema = new SchemaDefinition("S", "T", [Leaf("Reference", 1), Leaf("Notes", 2, "Reference, Remarks")]);
        Assert.Equal(["Reference", "Notes"], SchemaFieldMatcher.Match([new Label("Reference", null), new Label("Remarks", null)], schema).Paths);
    }

    [Fact]
    public void The_Display_Name_Is_Not_Used_For_Matching() =>
        Assert.Equal([null], Match(new Label("Bill To", null)));

    [Fact]
    public void A_Label_In_Two_Descriptions_Is_Left_Unmatched_And_Reported()
    {
        var result = SchemaFieldMatcher.Match([new Label("Bill No", null)], Schema);
        Assert.Null(result.Paths[0]);
        Assert.Equal(["Bill No"], result.Ambiguous);
    }

    [Fact]
    public void Grid_Headers_Match_Only_The_Columns_Of_The_Best_Fitting_Table()
    {
        var paths = Match(new("Description", "t1"), new("Qty", "t1"), new("Line Total", "t1"), new("Description", null));
        Assert.Equal(["LineItems.Description", "LineItems.Quantity", "LineItems.Amount", "Description"], paths);
    }

    [Fact]
    public void Apply_Renames_Matched_Fields_And_Keeps_The_Document_Label()
    {
        var fields = new List<ExtractedField> { new() { Name = "Inv #", Value = "INV-1" }, new() { Name = "Unknown Thing", Value = "x" } };
        SchemaFieldMatcher.Apply(fields, Schema);
        Assert.Equal(("InvoiceNumber", "Inv #"), (fields[0].Name, fields[0].SourceLabel));
        Assert.Equal(("Unknown Thing", (string?)null), (fields[1].Name, fields[1].SourceLabel));
    }

    [Theory]
    [InlineData("Inv No", "InvoiceNumber")]
    [InlineData("Ref.", "Reference")]
    [InlineData("PO Number", "PurchaseOrderNumber")]
    [InlineData("Bill Addr", "BillAddress")]
    [InlineData("Desc", "Description")]
    [InlineData("Tot Amt", "TotalAmount")]
    [InlineData("Bal", "Balance")]
    [InlineData("Acct No", "AccountNumber")]
    [InlineData("Ph", "Phone")]
    public void More_Abbreviations_Match_Field_Names(string label, string fieldName)
    {
        var schema = new SchemaDefinition("S", "T", [Leaf(fieldName, 1)]);
        Assert.Equal([fieldName], SchemaFieldMatcher.Match([new Label(label, null)], schema).Paths);
    }

    [Fact]
    public void Keys_Split_CamelCase_And_Expand_Abbreviations()
    {
        Assert.Equal("invoicenumber", SchemaFieldMatcher.Key("InvoiceNumber"));
        Assert.Equal("totalamount", SchemaFieldMatcher.Key("Total Amt."));
        Assert.Equal("invoicenumber", SchemaFieldMatcher.Key("Inv #"));
    }

    [Theory]
    [InlineData("InvoiceNumber", 1.00)]
    [InlineData("Invoice Number", 1.00)]
    [InlineData("invoice number", 0.95)]
    [InlineData("INVOICE_NUMBER", 0.95)]
    [InlineData("Invoice No.", 0.90)]
    [InlineData("Bill No", 0.90)]
    [InlineData("bill  no", 0.85)]
    [InlineData("Inv #", 0.90)]
    public void Match_Quality_Follows_How_Closely_The_Label_Is_The_Field(string label, double expected) =>
        Assert.Equal((decimal)expected, SchemaFieldMatcher.MatchQuality(label, (FieldDefinition)Schema.Fields[0]));

    [Theory]
    [InlineData(0.9, 1.00, 0.9)]
    [InlineData(0.9, 0.85, 0.76)]
    [InlineData(0.0, 1.00, 0.5)]
    public void Confidence_Is_Engine_Score_Times_Match_Quality(double engine, double quality, double expected) =>
        Assert.Equal((decimal)expected, SchemaFieldMatcher.Score((decimal)engine, (decimal)quality));

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.0)]
    [InlineData(0.5)]
    public void Apply_Scores_An_Ocr_Field_Like_A_Regular_Pdf_Field(double ocr)
    {
        var fields = new List<ExtractedField> { new() { Name = "InvoiceNumber", Value = "A1", Confidence = (decimal)ocr } };
        SchemaFieldMatcher.Apply(fields, Schema);
        Assert.Equal(1m, fields[0].Confidence);
    }

    [Fact]
    public void Apply_Does_Not_Lower_A_Regular_Pdf_Score()
    {
        var fields = new List<ExtractedField> { new() { Name = "InvoiceNumber", Value = "A1", Confidence = 1m } };
        SchemaFieldMatcher.Apply(fields, Schema);
        Assert.Equal(1m, fields[0].Confidence);
    }

    [Theory]
    [InlineData(FieldDataType.Decimal, "abc")]
    [InlineData(FieldDataType.Number, "abc")]
    [InlineData(FieldDataType.Integer, "1.5")]
    [InlineData(FieldDataType.Date, "not a date")]
    [InlineData(FieldDataType.Boolean, "maybe")]
    [InlineData(FieldDataType.String, "INV-1")]
    public void Type_Mismatch_Does_Not_Lower_Confidence(FieldDataType type, string value)
    {
        var schema = new SchemaDefinition("Test", "Test", [new FieldDefinition("Value", type, false, null, 1)]);
        var fields = new List<ExtractedField> { new() { Name = "Value", Value = value, Confidence = 0.9m } };
        SchemaFieldMatcher.Apply(fields, schema);
        Assert.Equal(1m, fields[0].Confidence);
    }

    [Fact]
    public void Apply_Scores_A_Keyword_Match_Lower_Than_A_Name_Match()
    {
        var fields = new List<ExtractedField>
        {
            new() { Name = "InvoiceNumber", Value = "A1", Confidence = 0.9m },
            new() { Name = "Inv #", Value = "A2", Confidence = 0.9m },
        };
        SchemaFieldMatcher.Apply(fields, Schema);
        Assert.Equal(1m, fields[0].Confidence);
        Assert.Equal(0.9m, fields[1].Confidence);
    }

    [Theory]
    [InlineData("InvoiceNumber", 1.00)]
    [InlineData("invoice number", 0.95)]
    [InlineData("INVOICE_NUMBER", 0.95)]
    [InlineData("Invoice No.", 0.90)]
    [InlineData("Bill No", 0.90)]
    [InlineData("bill  NO", 0.85)]
    public void Match_Quality_Follows_How_The_Label_Matched(string label, double expected)
    {
        var field = Leaf("InvoiceNumber", 1, "Inv #, Bill No");
        Assert.Equal((decimal)expected, SchemaFieldMatcher.MatchQuality(label, field));
    }

    [Fact]
    public void Match_Quality_Is_Lowest_For_Any_Other_Match() =>
        Assert.Equal(0.80m, SchemaFieldMatcher.MatchQuality("Totally Different", Leaf("InvoiceNumber", 1, "Inv #")));

    [Fact]
    public void A_Misspelled_Table_Header_Matches_The_Closest_Column() =>
        Assert.Equal(["LineItems.Description", "LineItems.Quantity", "LineItems.Amount"],
            Match(new("Descriptin", "t1"), new("Quantty", "t1"), new("Amoun", "t1")));

    [Fact]
    public void A_Misspelled_Label_Outside_A_Table_Is_Not_Guessed() =>
        Assert.Equal([null], Match(new Label("Invoce Numbr", null)));

    private static readonly SchemaDefinition ContractSchema = new("Contract", "Contract",
    [
        Leaf("effectiveDate", 1),
        new FieldDefinition("contractTable", FieldDataType.Table, false, null, 2, children: [Leaf("Field", 1), Leaf("Value", 2)]),
    ]);

    private static ExtractedField Pair(string name, string value, string? table) =>
        new() { Name = name, Value = value, Confidence = 0.95m, LocationMetadata = "{\"x\":1}", KeyValueTableId = table };

    [Fact]
    public void A_Two_Column_Table_Whose_First_Row_Names_A_Schema_Tables_Columns_Becomes_Its_Rows()
    {
        var fields = new List<ExtractedField>
        {
            Pair("Field", "Value", "t1"),
            Pair("Effective Date", "September 01, 2026", "t1"),
            Pair("Purpose", "Services", "t1"),
        };

        var placed = SchemaFieldMatcher.PlaceTableRows(fields, ContractSchema);

        Assert.Equal(2, placed);
        Assert.Equal(["contractTable.Field", "contractTable.Value", "contractTable.Field", "contractTable.Value"], fields.Select(f => f.Name));
        Assert.Equal(["Effective Date", "September 01, 2026", "Purpose", "Services"], fields.Select(f => f.Value));
        Assert.DoesNotContain(fields, f => f.Name == "effectiveDate");
    }

    [Fact]
    public void A_Placed_Table_Row_Highlights_Its_Label_Cell_And_Its_Value_Cell_Separately()
    {
        var pair = Pair("Purpose", "Services", "t1");
        pair.LabelLocationMetadata = "{\"label\":1}";
        pair.ValueLocationMetadata = "{\"value\":1}";
        var fields = new List<ExtractedField> { Pair("Field", "Value", "t1"), pair };

        SchemaFieldMatcher.PlaceTableRows(fields, ContractSchema);

        Assert.Equal(["{\"label\":1}", "{\"value\":1}"], fields.Select(f => f.LocationMetadata));
    }

    [Fact]
    public void A_Two_Column_Table_Without_A_Matching_Header_Row_Stays_Plain_Pairs()
    {
        var fields = new List<ExtractedField> { Pair("Effective Date", "September 01, 2026", "t1"), Pair("Purpose", "Services", "t1") };

        Assert.Equal(0, SchemaFieldMatcher.PlaceTableRows(fields, ContractSchema));
        Assert.Equal(["Effective Date", "Purpose"], fields.Select(f => f.Name));
    }

    [Fact]
    public void Pairs_Outside_Tables_Are_Left_Alone_By_Table_Row_Placement()
    {
        var fields = new List<ExtractedField> { Pair("Field", "Value", null), Pair("Effective Date", "X", null) };

        Assert.Equal(0, SchemaFieldMatcher.PlaceTableRows(fields, ContractSchema));
        Assert.Equal(["Field", "Effective Date"], fields.Select(f => f.Name));
    }
}
