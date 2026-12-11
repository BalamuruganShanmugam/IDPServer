using System.Text.Json;
using BoldIdp.Application.Extraction;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// insurance_claim_01.png: the first and last rows of the claim table came back with Claimed and Approved merged into one cell
/// ("$1,450.00 $1,450.00", box covering both columns) and no Approved cell, so every Approved value moved up a row. Merged cells are now split
/// across the columns their box covers.
/// </summary>
public sealed class LayoutTableMergedCellTests
{
    private static string Cell(int row, int col, string text, decimal x, decimal y, decimal w, decimal h = 36) =>
        $"{{\"RowStart\":{row},\"ColStart\":{col},\"ColSpan\":1,\"Content\":{{\"Text\":{JsonSerializer.Serialize(text)}}},\"Rect\":[{x},{y},{w},{h}]}}";

    private static string Table(params string[][] rows) =>
        "{\"Pages\":[{\"PageNumber\":1,\"Width\":2475,\"Height\":3200,\"PageObjects\":[{\"Type\":\"Table\",\"Confidence\":0.6,\"Rows\":[" +
        string.Join(",", rows.Select(r => "{\"Cells\":[" + string.Join(",", r) + "]}")) + "]}]}]}";

    private static string[] Header => [Cell(0, 0, "ITEM / DAMAGE", 48, 806, 720), Cell(0, 1, "CLAIMED", 767, 806, 677), Cell(0, 2, "APPROVED", 1443, 806, 313)];

    private static List<(string Name, string Value)> Grid(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").Where(f => f.TableId is not null).Select(f => (f.Name, f.Value)).ToList();
    }

    [Fact]
    public void A_Cell_Merged_Over_Two_Columns_Is_Split_So_Every_Row_Keeps_Its_Own_Values()
    {
        var json = Table(
            Header,
            [Cell(1, 0, "Rear Bumper Replacement", 48, 842, 724), Cell(1, 1, "$1,450.00 $1,450.00", 767, 843, 992)],
            [Cell(2, 0, "Trunk Lid Repair", 48, 878, 721), Cell(2, 1, "$2,100.00", 768, 878, 676), Cell(2, 2, "$1,900.00", 1443, 879, 313)],
            [Cell(3, 0, "Rental Car (10 days)", 47, 986, 717), Cell(3, 1, "$450.00 $400.00", 760, 986, 982)]);

        var grid = Grid(json);

        Assert.Equal(["$1,450.00", "$1,900.00", "$400.00"], grid.Where(f => f.Name == "Approved").Select(f => f.Value));
        Assert.Equal(["$1,450.00", "$2,100.00", "$450.00"], grid.Where(f => f.Name == "Claimed").Select(f => f.Value));
    }

    [Fact]
    public void Text_That_Is_Not_One_Value_Per_Column_Is_Not_Split()
    {
        var json = Table(
            Header,
            [Cell(1, 0, "Rear Bumper", 48, 842, 724), Cell(1, 1, "Pending review", 767, 843, 992)]);

        Assert.Contains(("Claimed", "Pending review"), Grid(json));
        Assert.DoesNotContain(Grid(json), f => f.Name == "Approved");
    }

    [Fact]
    public void A_Wide_Cell_Next_To_A_Filled_Column_Is_Not_Split()
    {
        var json = Table(
            Header,
            [Cell(1, 0, "Paint & Labor", 48, 950, 716), Cell(1, 1, "$1,250.00 $50.00", 763, 950, 990), Cell(1, 2, "$1,150.00", 1444, 951, 305)]);

        var grid = Grid(json);

        Assert.Contains(("Claimed", "$1,250.00 $50.00"), grid);
        Assert.Equal(["$1,150.00"], grid.Where(f => f.Name == "Approved").Select(f => f.Value));
    }

    [Fact]
    public void A_Merged_Cell_With_The_Wrong_Column_Number_Is_Placed_By_Its_Position_And_Split()
    {
        // insurance_claim_02.png: the last row's merged amounts came back with column 0, the same as the item name beside them.
        var json = Table(
            Header,
            [Cell(1, 0, "Plumbing Repair", 46, 950, 715), Cell(1, 1, "$950.00", 760, 950, 683), Cell(1, 2, "$950.00", 1442, 951, 307)],
            [Cell(2, 0, "Content Cleaning", 47, 986, 713), Cell(2, 0, "$1,200.00 $1,100.00", 760, 986, 989)]);

        var grid = Grid(json);

        Assert.Equal(["Plumbing Repair", "Content Cleaning"], grid.Where(f => f.Name == "Item / damage").Select(f => f.Value));
        Assert.Equal(["$950.00", "$1,200.00"], grid.Where(f => f.Name == "Claimed").Select(f => f.Value));
        Assert.Equal(["$950.00", "$1,100.00"], grid.Where(f => f.Name == "Approved").Select(f => f.Value));
    }

    [Fact]
    public void A_Merged_Cell_On_A_Row_Of_Its_Own_Still_Lines_Up()
    {
        var json = Table(
            Header,
            [Cell(1, 0, "Content Cleaning", 47, 986, 713)],
            [Cell(2, 0, "$1,200.00 $1,100.00", 760, 986, 989)]);

        var grid = Grid(json);

        Assert.Equal(["Content Cleaning"], grid.Where(f => f.Name == "Item / damage").Select(f => f.Value));
        Assert.Equal(["$1,200.00"], grid.Where(f => f.Name == "Claimed").Select(f => f.Value));
        Assert.Equal(["$1,100.00"], grid.Where(f => f.Name == "Approved").Select(f => f.Value));
    }
}
