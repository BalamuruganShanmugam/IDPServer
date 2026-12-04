using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Risky schema edits (removed, renamed, retyped fields) are listed; safe edits are not.</summary>
public sealed class SchemaChangeAnalyzerTests
{
    private static FieldDefinition Leaf(string name, FieldDataType type = FieldDataType.String, string? hint = null) =>
        new(name, type, false, hint is null ? null : [hint], 1);

    private static SchemaDefinition Schema(params FieldDefinition[] fields) => new("S", "T", fields);

    private static FieldDefinition Table(string name, params FieldDefinition[] columns) =>
        new(name, FieldDataType.Table, false, null, 1, children: columns);

    [Fact]
    public void Adding_A_Field_And_Editing_Keywords_Are_Safe() =>
        Assert.Empty(SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Leaf("InvoiceNumber")),
            Schema(Leaf("InvoiceNumber", hint: "Inv No"), Leaf("PoNumber"))));

    [Fact]
    public void A_Removed_Field_Is_Reported() =>
        Assert.Equal(["Removed: InvoiceNumber"], SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Leaf("InvoiceNumber"), Leaf("Total")), Schema(Leaf("Total"))));

    [Fact]
    public void One_Removed_And_One_Added_Of_The_Same_Type_Is_A_Rename() =>
        Assert.Equal(["Renamed: InvoiceNumber to InvoiceNo"], SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Leaf("InvoiceNumber")), Schema(Leaf("InvoiceNo"))));

    [Fact]
    public void A_Removed_Field_With_A_New_Field_Of_Another_Type_Is_A_Removal() =>
        Assert.Equal(["Removed: InvoiceNumber"], SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Leaf("InvoiceNumber")), Schema(Leaf("Total", FieldDataType.Number))));

    [Fact]
    public void A_Changed_Type_Is_Reported() =>
        Assert.Equal(["Type changed: Total (String to Number)"], SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Leaf("Total")), Schema(Leaf("Total", FieldDataType.Number))));

    [Fact]
    public void Table_Columns_Are_Compared_By_Dotted_Path() =>
        Assert.Equal(["Removed: LineItems.Quantity"], SchemaChangeAnalyzer.FindBreakingChanges(
            Schema(Table("LineItems", Leaf("Description"), Leaf("Quantity"))),
            Schema(Table("LineItems", Leaf("Description")))));

    [Fact]
    public void Names_Are_Compared_Ignoring_Case() =>
        Assert.Empty(SchemaChangeAnalyzer.FindBreakingChanges(Schema(Leaf("InvoiceNumber")), Schema(Leaf("invoicenumber"))));
}
