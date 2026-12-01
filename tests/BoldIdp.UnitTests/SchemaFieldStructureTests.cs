using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>FR-7D.1: tables with columns, groups and "Allow multiple items", following the ABBYY Vantage field model.</summary>
public sealed class SchemaFieldStructureTests
{
    private static FieldDefinition Leaf(string name, int order, FieldDataType type = FieldDataType.String, bool multiple = false, string? pattern = null) =>
        new(name, type, false, null, pattern, null, order, multipleItems: multiple);

    private static FieldDefinition Table(string name, int order, params FieldDefinition[] columns) =>
        new(name, FieldDataType.Table, false, null, null, null, order, children: columns);

    private static FieldDefinition Group(string name, int order, bool multiple, params FieldDefinition[] members) =>
        new(name, FieldDataType.Object, false, null, null, null, order, multipleItems: multiple, children: members);

    private static IReadOnlyList<string> Check(params FieldDefinition[] fields) =>
        SchemaFieldStructure.Check(new SchemaDefinition("Invoice Processing", "Invoice", fields));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void New_Properties_Default_To_Single_Value_Without_Children()
    {
        var f = new FieldDefinition("A", FieldDataType.String, false, null, null, null, 1);
        Assert.False(f.MultipleItems);
        Assert.Empty(f.Children);
    }

    [Fact]
    public void Table_With_Typed_Columns_Is_Valid()
    {
        var errors = Check(Leaf("InvoiceNumber", 1),
            Table("LineItems", 2, Leaf("Description", 1), Leaf("Quantity", 2, FieldDataType.Number), Leaf("Amount", 3, FieldDataType.Currency)));
        Assert.Empty(errors);
    }

    [Fact]
    public void Table_Needs_At_Least_One_Column() =>
        Assert.Contains(Check(Table("LineItems", 1)), e => e.Contains("Table 'LineItems' needs at least one column"));

    [Fact]
    public void Table_Cannot_Allow_Multiple_Items()
    {
        var table = new FieldDefinition("LineItems", FieldDataType.Table, false, null, null, null, 1, multipleItems: true, children: [Leaf("A", 1)]);
        Assert.Contains(Check(table), e => e.Contains("cannot allow multiple items; its rows already repeat"));
    }

    [Fact]
    public void Column_Cannot_Allow_Multiple_Items() =>
        Assert.Contains(Check(Table("LineItems", 1, Leaf("Description", 1, multiple: true))),
            e => e.Contains("Column 'LineItems.Description' cannot allow multiple items"));

    [Theory]
    [InlineData(FieldDataType.Table)]
    [InlineData(FieldDataType.Object)]
    [InlineData(FieldDataType.Array)]
    public void Column_Must_Be_A_Simple_Field(FieldDataType type)
    {
        var column = new FieldDefinition("Nested", type, false, null, null, null, 1, children: [Leaf("X", 1)]);
        Assert.Contains(Check(Table("LineItems", 1, column)), e => e.Contains("Column 'LineItems.Nested' must be a simple field"));
    }

    [Fact]
    public void Simple_Field_Can_Allow_Multiple_Items() =>
        Assert.Empty(Check(Leaf("PurchaseOrderNumber", 1, multiple: true)));

    [Fact]
    public void Simple_Field_Cannot_Have_Children()
    {
        var field = new FieldDefinition("Total", FieldDataType.Currency, false, null, null, null, 1, children: [Leaf("X", 1)]);
        Assert.Contains(Check(field), e => e.Contains("Field 'Total' is a currency field and cannot have columns or child fields"));
    }

    [Fact]
    public void Repeating_Group_Can_Hold_Fields_Tables_And_Groups()
    {
        var group = Group("Accounts", 1, true,
            Leaf("AccountNumber", 1),
            Table("Transactions", 2, Leaf("Date", 1, FieldDataType.Date), Leaf("Amount", 2, FieldDataType.Currency)),
            Group("Holder", 3, false, Leaf("Name", 1)));
        Assert.Empty(Check(group));
    }

    [Fact]
    public void Group_Needs_At_Least_One_Field() =>
        Assert.Contains(Check(Group("Holder", 1, false)), e => e.Contains("Group 'Holder' needs at least one field"));

    [Fact]
    public void Sibling_Names_Are_Unique_But_Columns_May_Reuse_Top_Level_Names()
    {
        Assert.Contains(Check(Table("LineItems", 1, Leaf("Amount", 1), Leaf("amount", 2))), e => e.Contains("Duplicate field name: LineItems.Amount"));
        Assert.Empty(Check(Leaf("Description", 1), Table("LineItems", 2, Leaf("Description", 1))));
    }

    [Fact]
    public void Child_Display_Order_Is_Unique_Within_Its_Parent() =>
        Assert.Contains(Check(Table("LineItems", 1, Leaf("A", 1), Leaf("B", 1))), e => e.Contains("Duplicate display order 1 in 'LineItems'"));

    [Fact]
    public void Child_Pattern_Is_Checked() =>
        Assert.Contains(Check(Table("LineItems", 1, Leaf("Code", 1, pattern: "([unclosed"))), e => e.Contains("Invalid pattern for field: LineItems.Code"));

    [Fact]
    public void Child_Name_Cannot_Contain_A_Dot() =>
        Assert.Contains(Check(Table("LineItems", 1, Leaf("Unit.Price", 1))), e => e.Contains("cannot contain '.'"));

    [Fact]
    public void Nesting_Is_Limited()
    {
        var field = Leaf("Deepest", 1);
        for (var i = 0; i < SchemaFieldStructure.MaxDepth; i++) field = Group($"G{i}", 1, false, field);
        Assert.Contains(Check(field), e => e.Contains("nested too deeply"));
    }

    [Fact]
    public void Nesting_Allows_Three_Levels_As_In_Abbyy()
    {
        // Level 1 repeating group, level 2 table, level 3 columns.
        Assert.Empty(Check(Group("Accounts", 1, true, Table("Transactions", 1, Leaf("Date", 1, FieldDataType.Date)))));
        Assert.Contains(Check(Group("A", 1, false, Group("B", 1, false, Group("C", 1, false, Leaf("D", 1))))), e => e.Contains("'A.B.C.D' is nested too deeply"));
    }

    [Fact]
    public void A_Repeating_Group_Inside_A_Group_Cannot_Hold_Repeating_Content()
    {
        var inner = Group("Children", 1, true, Leaf("Name", 1), Leaf("Nicknames", 2, multiple: true));
        Assert.Contains(Check(Group("Family", 1, false, inner)), e => e.Contains("'Family.Children.Nicknames': a repeating group inside another group"));
        Assert.Empty(Check(Group("Family", 1, false, Group("Children", 1, true, Leaf("Name", 1)))));
    }

    [Fact]
    public void Definition_Checks_Include_Structure() =>
        Assert.Contains(SchemaDefinitionChecks.Check(new SchemaDefinition("Invoice Processing", "Invoice", [Table("LineItems", 1)])),
            e => e.Contains("needs at least one column"));

    [Fact]
    public void Flatten_Yields_Dotted_Paths()
    {
        var paths = SchemaFieldStructure.Flatten([Leaf("A", 1), Table("LineItems", 2, Leaf("Qty", 1))]).Select(x => x.Path);
        Assert.Equal(["A", "LineItems", "LineItems.Qty"], paths);
    }

    [Fact]
    public void Json_Round_Trips_Columns_And_Multiple_Items()
    {
        var schema = new SchemaDefinition("Invoice Processing", "Invoice",
            [Leaf("PoNumbers", 1, multiple: true), Table("LineItems", 2, Leaf("Amount", 1, FieldDataType.Currency))]);
        var json = JsonSerializer.Serialize(schema, Json);
        Assert.Contains("\"multipleItems\":true", json);
        Assert.Contains("\"children\":[{\"name\":\"Amount\"", json);
        Assert.Equal(schema, JsonSerializer.Deserialize<SchemaDefinition>(json, Json));
    }

    [Fact]
    public void Old_Json_Without_The_New_Properties_Still_Loads()
    {
        const string json = "{\"schemaName\":\"S\",\"documentType\":\"T\",\"fields\":[{\"name\":\"A\",\"dataType\":\"string\",\"required\":false,\"displayOrder\":1}]}";
        var field = JsonSerializer.Deserialize<SchemaDefinition>(json, Json)!.Fields[0];
        Assert.False(field.MultipleItems);
        Assert.Empty(field.Children);
    }

    [Fact]
    public void Missing_Column_Types_Are_Inferred_On_Import()
    {
        const string json = "{\"fields\":[{\"name\":\"LineItems\",\"dataType\":\"table\",\"children\":[{\"name\":\"UnitPrice\"}]}]}";
        Assert.Contains("\"dataType\":\"currency\"", SchemaFieldMetadata.FillMissingDataTypes(json));
    }

    [Fact]
    public void Long_Column_Display_Name_Is_Reported_With_Its_Path()
    {
        var column = new FieldDefinition("A", FieldDataType.String, false, null, null, null, 1, new string('x', 101));
        var schema = new SchemaDefinition("S", "T", [Table("LineItems", 1, column)]);
        Assert.Contains(SchemaFieldMetadata.Check(schema), e => e.Contains("'LineItems.A'"));
    }

    [Fact]
    public void Equality_Includes_The_New_Properties()
    {
        Assert.NotEqual(Leaf("A", 1), Leaf("A", 1, multiple: true));
        Assert.NotEqual(Table("T", 1, Leaf("A", 1)), Table("T", 1, Leaf("B", 1)));
        Assert.Equal(Table("T", 1, Leaf("A", 1)), Table("T", 1, Leaf("A", 1)));
    }
}
