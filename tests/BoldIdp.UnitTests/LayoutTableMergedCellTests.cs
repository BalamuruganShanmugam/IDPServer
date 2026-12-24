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
    public void A_Signed_Amount_Merged_With_The_Balance_Is_Split_Keeping_Its_Sign()
    {
        // Sample_Bank_Statement: "- 2,200.00 57,220.00" came back as one cell, so Balance was empty and the highlight covered both values.
        var json = Table(
            [Cell(0, 0, "Description", 48, 806, 300), Cell(0, 1, "Amount (INR)", 400, 806, 150), Cell(0, 2, "Balance (INR)", 560, 806, 150)],
            [Cell(1, 0, "Salary Credit", 48, 842, 300), Cell(1, 1, "+ 25,000.00", 400, 843, 140), Cell(1, 2, "73,250.00", 560, 843, 140)],
            [Cell(2, 0, "Online Shopping", 48, 878, 300), Cell(2, 1, "- 2,200.00 57,220.00", 400, 878, 300)]);

        var grid = Grid(json);

        Assert.Equal(["+ 25,000.00", "- 2,200.00"], grid.Where(f => f.Name == "Amount (inr)").Select(f => f.Value));
        Assert.Equal(["73,250.00", "57,220.00"], grid.Where(f => f.Name == "Balance (inr)").Select(f => f.Value));
    }

    [Fact]
    public void A_Heading_Joined_Over_Two_Columns_Is_Split_So_Both_Columns_Keep_Their_Values()
    {
        // Bank_Statement_Fields_and_Transactions_Table.pdf: one heading cell "Amount Balance" over two columns of amounts (0001).
        var json = Table(
            [Cell(0, 0, "Date", 46, 376, 80), Cell(0, 1, "Description", 126, 375, 165), Cell(0, 2, "Amount Balance", 292, 375, 252)],
            [Cell(1, 0, "03 Nov 2026", 46, 404, 79), Cell(1, 1, "Salary Credit", 126, 404, 167), Cell(1, 2, "+25,000.00", 292, 404, 193), Cell(1, 4, "73,250.00", 485, 405, 58)],
            [Cell(4, 0, "12 Nov 2026", 46, 506, 79), Cell(4, 1, "Electricity Bill", 125, 505, 174), Cell(4, 3, "-1,480.00", 298, 505, 186), Cell(4, 4, "57,420.00", 483, 506, 62)]);

        var grid = Grid(json);

        Assert.Equal(["+25,000.00", "-1,480.00"], grid.Where(f => f.Name == "Amount").Select(f => f.Value));
        Assert.Equal(["73,250.00", "57,420.00"], grid.Where(f => f.Name == "Balance").Select(f => f.Value));
        Assert.Equal(["Salary Credit", "Electricity Bill"], grid.Where(f => f.Name == "Description").Select(f => f.Value));
    }

    [Fact]
    public void A_Joined_Heading_Keeps_A_Two_Word_Label_Together()
    {
        // Sample_Purchase_Order_Schema_Matching.pdf: "Unit Price Amount" over the unit prices and the amounts (0001).
        var json = Table(
            [Cell(0, 0, "Item Code", 47, 295, 63), Cell(0, 1, "Description", 111, 296, 153), Cell(0, 2, "Quantity Unit Price Amount", 263, 295, 279), Cell(0, 2, "Quantity", 265, 296, 104), Cell(0, 3, "Unit Price Amount", 367, 294, 179)],
            [Cell(1, 0, "PEN-101", 46, 324, 63), Cell(1, 1, "Ballpoint Pens (Box)", 109, 324, 154), Cell(1, 2, "5", 264, 324, 106), Cell(1, 3, "300.00", 369, 325, 89), Cell(1, 6, "1500.00", 501, 325, 45)],
            [Cell(4, 0, "FLD-404", 46, 428, 62), Cell(4, 1, "File Folders", 108, 428, 161), Cell(4, 2, "10 200.00", 270, 428, 225), Cell(4, 2, "10", 270, 427, 99), Cell(4, 3, "200.00", 369, 428, 112), Cell(4, 5, "2000.00", 483, 428, 66)]);

        var grid = Grid(json);

        Assert.Equal(["5", "10"], grid.Where(f => f.Name == "Quantity").Select(f => f.Value));
        Assert.Equal(["300.00", "200.00"], grid.Where(f => f.Name == "Unit price").Select(f => f.Value));
        Assert.Equal(["1500.00", "2000.00"], grid.Where(f => f.Name == "Amount").Select(f => f.Value));
    }

    [Fact]
    public void A_Heading_Of_Several_Words_Over_One_Column_Stays_One_Heading()
    {
        var json = Table(
            [Cell(0, 0, "Item", 46, 376, 80), Cell(0, 1, "Description", 126, 375, 165), Cell(0, 2, "Net Amount", 292, 375, 252)],
            [Cell(1, 0, "A1", 46, 404, 79), Cell(1, 1, "Pens", 126, 404, 167), Cell(1, 2, "25.00", 292, 404, 250)],
            [Cell(2, 0, "A2", 46, 438, 79), Cell(2, 1, "Paper", 126, 438, 167), Cell(2, 2, "30.00", 292, 438, 250)]);

        Assert.Equal(["25.00", "30.00"], Grid(json).Where(f => f.Name == "Net amount").Select(f => f.Value));
    }

    [Fact]
    public void A_Joined_Heading_Whose_Words_Do_Not_Divide_Clearly_Is_Not_Guessed()
    {
        var json = Table(
            [Cell(0, 0, "Item", 46, 376, 80), Cell(0, 1, "Description", 126, 375, 165), Cell(0, 2, "Paid out Paid in", 292, 375, 252)],
            [Cell(1, 0, "A1", 46, 404, 79), Cell(1, 1, "Pens", 126, 404, 167), Cell(1, 2, "25.00", 292, 404, 193), Cell(1, 4, "73.00", 485, 405, 58)]);

        Assert.DoesNotContain(Grid(json), f => f.Name is "Paid" or "Paid out" or "In" or "Paid in");
    }

    [Fact]
    public void A_Form_Laid_Out_As_A_Table_Pairs_Each_Label_With_The_Value_Beside_It()
    {
        // Sample_Bank_Statement: the top block is a Table of "label | value | label | value" rows. Read as a grid with the first row as header,
        // Bank Name came back as "Account Number" and Currency as "Account Name".
        var json = Table(
            [Cell(0, 0, "Bank Name", 54, 107, 100), Cell(0, 1, "Northstar Bank", 159, 107, 150), Cell(0, 2, "Currency", 324, 107, 100), Cell(0, 3, "INR", 436, 107, 100)],
            [Cell(1, 0, "Account Number", 54, 138, 100), Cell(1, 1, "458901237654", 159, 138, 150), Cell(1, 2, "Account Name", 324, 138, 100), Cell(1, 3, "Balamurugan S", 436, 138, 100)],
            [Cell(2, 0, "Account Holder Address", 54, 169, 100), Cell(2, 1, "24 Lake View Road, Chennai", 159, 169, 380)],
            [Cell(3, 0, "Statement Period", 54, 200, 100), Cell(3, 1, "01 Nov 2026 - 30 Nov 2026", 159, 200, 380)]);

        var pairs = KeyValues(json);

        Assert.Contains(("Bank name", "Northstar Bank"), pairs);
        Assert.Contains(("Currency", "INR"), pairs);
        Assert.Contains(("Account number", "458901237654"), pairs);
        Assert.Contains(("Account name", "Balamurugan S"), pairs);
        Assert.Contains(("Statement period", "01 Nov 2026 - 30 Nov 2026"), pairs);
    }

    private static List<(string Name, string Value)> KeyValues(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").Select(f => (f.Name, f.Value)).ToList();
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
