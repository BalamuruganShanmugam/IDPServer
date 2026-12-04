using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Review data form structure (ABBYY Vantage Manual Review): extracted fields placed on schema tables and groups.</summary>
public sealed class ReviewFieldStructureTests
{
    private static FieldDefinition Leaf(string name, int order, bool required = false) =>
        new(name, FieldDataType.String, required, null, order);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1, required: true),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, 3, children: [Leaf("Description", 1, required: true), Leaf("Amount", 2)]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, 4, children: [Leaf("Iban", 1), Leaf("Description", 2)]),
    ]);

    private static IReadOnlyList<ReviewFieldPlacement> Place(params string[] names) => ReviewFieldStructure.Place(names, Schema);

    [Fact]
    public void Nodes_Follow_The_Schema_With_Kinds_And_Paths()
    {
        var nodes = ReviewFieldStructure.Nodes(Schema);
        Assert.Equal(["field", "table", "group"], nodes.Select(n => n.Kind));
        Assert.Equal(["LineItems.Description", "LineItems.Amount"], nodes[1].Children.Select(c => c.Path));
        Assert.True(nodes[1].Children[0].Required);
    }

    [Fact]
    public void Numbered_Names_Become_Table_Rows()
    {
        var p = Place("InvoiceNumber", "Amount", "Amount (2)", "Invoice Number");
        Assert.Equal(new ReviewFieldPlacement("InvoiceNumber", null, true), p[0]);
        Assert.Equal(new ReviewFieldPlacement("LineItems.Amount", 1, false), p[1]);
        Assert.Equal(new ReviewFieldPlacement("LineItems.Amount", 2, false), p[2]);
        Assert.Equal("InvoiceNumber", p[3].SchemaPath);
    }

    [Fact]
    public void The_Same_Name_Stored_Again_Is_The_Next_Row()
    {
        var p = Place("Amount", "Amount");
        Assert.Equal([1, 2], p.Select(x => x.RowIndex ?? 0));
    }

    [Fact]
    public void Dotted_Names_Are_Matched_By_Path_And_Ambiguous_Names_Stay_Unplaced()
    {
        var p = Place("LineItems.Description (3)", "Payment.Description", "Description", "Unknown");
        Assert.Equal(new ReviewFieldPlacement("LineItems.Description", 3, true), p[0]);
        Assert.Equal(new ReviewFieldPlacement("Payment.Description", null, false), p[1]);
        Assert.Null(p[2].SchemaPath);
        Assert.Null(p[3].SchemaPath);
    }

    [Fact]
    public void Group_Members_Do_Not_Repeat()
    {
        var p = Place("Iban");
        Assert.Equal(new ReviewFieldPlacement("Payment.Iban", null, false), p[0]);
    }
}
