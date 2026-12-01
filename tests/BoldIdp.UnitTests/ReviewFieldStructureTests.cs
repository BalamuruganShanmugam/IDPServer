using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Review data form structure (ABBYY Vantage Manual Review): extracted fields placed on schema tables, groups and multiple-items fields.</summary>
public sealed class ReviewFieldStructureTests
{
    private static FieldDefinition Leaf(string name, int order, bool required = false, bool multiple = false) =>
        new(name, FieldDataType.String, required, null, null, null, order, multipleItems: multiple);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1, required: true),
        Leaf("PoNumbers", 2, multiple: true),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, null, null, 3, children: [Leaf("Description", 1, required: true), Leaf("Amount", 2)]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, null, null, 4, children: [Leaf("Iban", 1), Leaf("Description", 2)]),
        new FieldDefinition("Accounts", FieldDataType.Object, false, null, null, null, 5, multipleItems: true, children: [Leaf("AccountNumber", 1)]),
    ]);

    private static IReadOnlyList<ReviewFieldPlacement> Place(params string[] names) => ReviewFieldStructure.Place(names, Schema);

    [Fact]
    public void Nodes_Follow_The_Schema_With_Kinds_And_Paths()
    {
        var nodes = ReviewFieldStructure.Nodes(Schema);
        Assert.Equal(["field", "multiple", "table", "group", "group"], nodes.Select(n => n.Kind));
        Assert.Equal(["LineItems.Description", "LineItems.Amount"], nodes[2].Children.Select(c => c.Path));
        Assert.True(nodes[2].Children[0].Required);
        Assert.True(nodes[4].MultipleItems);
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
        var p = Place("Amount", "Amount", "PoNumbers", "PoNumbers");
        Assert.Equal([1, 2, 1, 2], p.Select(x => x.RowIndex ?? 0));
        Assert.Equal("PoNumbers", p[3].SchemaPath);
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
    public void Group_Members_Repeat_Only_In_A_Repeating_Group()
    {
        var p = Place("Iban", "AccountNumber", "AccountNumber (2)");
        Assert.Equal(new ReviewFieldPlacement("Payment.Iban", null, false), p[0]);
        Assert.Equal(new ReviewFieldPlacement("Accounts.AccountNumber", 2, false), p[2]);
    }
}
