using BoldIdp.Application.Extraction;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Found in the Azure OpenAI test of 30 December 2026: receipt items marked with x were lost, and a passport had no full name.</summary>
public sealed class ReceiptAndNameTests
{
    [Fact]
    public void Items_with_a_marked_quantity_are_a_table()
    {
        var table = Assert.Single(TextTableReader.Read(["MONTANA RESTAURANT RECEIPT", "Receipt No: RCP1001", "Date: 15/10/2026", "Burger x2 25.00", "Pizza x1 18.50", "Pasta x1 12.00", "Total: 89.50"]));

        Assert.Equal(["Description", "Quantity", "Amount"], table.Columns);
        Assert.Equal(["Burger|2|25.00", "Pizza|1|18.50", "Pasta|1|12.00"], table.Rows.Select(r => string.Join('|', r.Cells)));
        Assert.Equal([3, 4, 5], table.Rows.Select(r => r.Line));
    }

    [Fact]
    public void The_quantity_can_come_first()
    {
        var table = Assert.Single(TextTableReader.Read(["2 x Flat white 7.60", "1 x Almond croissant $3.40", "Subtotal 11.00"]));
        Assert.Equal(["Flat white|2|7.60", "Almond croissant|1|$3.40"], table.Rows.Select(r => string.Join('|', r.Cells)));
    }

    [Theory]
    [InlineData("Burger x2 25.00", "Thank you")]
    [InlineData("Plank 4 x 2 5.00", "Plank 6 x 2 7.00")]
    [InlineData("2 x 4 timber 5.00", "2 x 6 timber 7.00")]
    [InlineData("Total x2 25.00", "Tax x1 3.00")]
    [InlineData("Building x2", "Floor x3")]
    public void Sizes_totals_and_single_lines_are_not_items(string first, string second) =>
        Assert.Empty(TextTableReader.Read([first, second]));

    private static ExtractedField Field(string name, string value) => new() { Name = name, Value = value, Confidence = 0.9m, PageNumber = 1 };

    private static List<ExtractedField> Passport(params ExtractedField[] fields)
    {
        var schema = new SystemSchemaPackageLibrary().FindByDocumentType("Passport")!.Schema;
        var list = fields.ToList();
        SchemaFieldMatcher.Apply(list, schema);
        SchemaFieldMatcher.JoinNameParts(list, schema);
        return list;
    }

    [Theory]
    [InlineData("Surname", "Given Names")]
    [InlineData("LAST NAME", "First Name")]
    [InlineData("Family name", "GIVEN NAME")]
    public void Surname_and_given_names_become_the_full_name(string surname, string given)
    {
        var name = Assert.Single(Passport(Field(surname, "MITCHELL"), Field(given, "ROBERT JOHN")), f => f.Name == "FullName");
        Assert.Equal(("ROBERT JOHN MITCHELL", $"{given} + {surname}", 0.90m), (name.Value, name.SourceLabel, name.Confidence));
    }

    [Fact]
    public void A_printed_full_name_is_kept()
    {
        var name = Assert.Single(Passport(Field("Full Name", "Robert J. Mitchell"), Field("Surname", "MITCHELL"), Field("Given Names", "ROBERT JOHN")), f => f.Name == "FullName");
        Assert.Equal("Robert J. Mitchell", name.Value);
    }

    [Fact]
    public void Nothing_is_guessed_when_a_part_is_missing_or_unclear()
    {
        Assert.DoesNotContain(Passport(Field("Surname", "MITCHELL")), f => f.Name == "FullName");
        Assert.DoesNotContain(Passport(Field("Surname", "MITCHELL"), Field("Surname", "ADAMS"), Field("Given Names", "ROBERT")), f => f.Name == "FullName");
    }

    [Theory]
    [InlineData("PONumber", "PO Number")]
    [InlineData("PONumber", "P.O. Number")]
    [InlineData("PODate", "PO Date")]
    [InlineData("TotalAmount", "Total")]
    [InlineData("SubtotalAmount", "Subtotal")]
    public void Common_labels_fill_the_schema_field(string field, string label)
    {
        var schema = new SchemaDefinition("S", "T", [new FieldDefinition(field, FieldDataType.String, false, null, 1)]);
        Assert.Equal(field, SchemaFieldMatcher.Match([new SchemaFieldMatcher.Label(label, null)], schema).Paths[0]);
    }

    [Fact]
    public void Total_does_not_replace_a_label_that_names_the_field_and_is_not_guessed_when_printed_twice()
    {
        var schema = new SchemaDefinition("S", "T", [new FieldDefinition("TotalAmount", FieldDataType.Number, false, null, 1)]);
        Assert.Equal([null, "TotalAmount"], SchemaFieldMatcher.Match([new("Total", null), new("Total Amount", null)], schema).Paths);
        Assert.Equal([null, null], SchemaFieldMatcher.Match([new("Total", null), new("Total", null)], schema).Paths);
        Assert.Equal([null], SchemaFieldMatcher.Match([new("Total", "grid")], schema).Paths);
    }

    [Theory]
    [InlineData("4,690.00", "SubtotalAmount")]
    [InlineData("INR 5,534.20", "SubtotalAmount")]
    [InlineData("4,690.00 844.20", "Subtotal")]
    [InlineData("See page two", "Subtotal")]
    public void Subtotal_is_used_only_when_its_value_is_one_amount(string value, string expectedName)
    {
        var schema = new SchemaDefinition("S", "T", [new FieldDefinition("SubtotalAmount", FieldDataType.Number, false, null, 1)]);
        var field = new ExtractedField { Name = "Subtotal", Value = value };
        SchemaFieldMatcher.Apply([field], schema);
        Assert.Equal(expectedName, field.Name);
    }
}
