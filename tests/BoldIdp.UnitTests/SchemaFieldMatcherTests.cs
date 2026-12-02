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
        new(name, FieldDataType.String, false, description is null ? null : [description], null, null, order, displayName);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1, "Inv #, Bill No"),
        Leaf("BillToName", 2, displayName: "Bill To Name"),
        Leaf("Description", 3),
        Leaf("Reference", 4, "Ref, Bill No"),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, null, null, 5,
            children: [Leaf("Description", 1), Leaf("Quantity", 2), Leaf("Amount", 3, "Line Total")]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, null, null, 6, children: [Leaf("Iban", 1, "Account No")]),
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

    [Fact]
    public void Keys_Split_CamelCase_And_Expand_Abbreviations()
    {
        Assert.Equal("invoicenumber", SchemaFieldMatcher.Key("InvoiceNumber"));
        Assert.Equal("totalamount", SchemaFieldMatcher.Key("Total Amt."));
        Assert.Equal("invnumber", SchemaFieldMatcher.Key("Inv #"));
    }
}
