using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// A scanned invoice (01_invoice.png) was classified as an invoice from its text, but the bordered box holding "Invoice #", "Date" and
/// "PO Number" gave no fields: the field reader only read a fixed list of object types and one text shape, while classification read them all.
/// These tests pin the wider reading and that page numbers, pictures and the old shapes behave as before.
/// </summary>
public sealed class ScannedBoxExtractionTests
{
    private static string[] Pairs(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "Syncfusion Smart Data Extraction")
            .Select(f => $"{f.Name}={f.Value}").ToArray();
    }

    private static string Page(string objects) => "{\"Pages\":[{\"PageNumber\":1,\"Width\":600,\"Height\":800,\"PageObjects\":[" + objects + "]}]}";

    [Theory]
    [InlineData("Paragraph")]
    [InlineData("List")]
    [InlineData("Caption")]
    public void A_Box_Of_Label_Value_Lines_Is_Read_Whatever_Its_Type(string type)
    {
        var json = Page("{\"Type\":\"" + type + "\",\"Bounds\":[60,110,440,62],\"Content\":{\"Text\":\"Invoice #: INV-2024-001847\\nDate: 12/18/2024\\nDue Date: 01/17/2025\\nPO Number: PO-2024-56789\"},\"Confidence\":0.9}");

        Assert.Equal(["Invoice #=INV-2024-001847", "Date=12/18/2024", "Due date=01/17/2025", "Po number=PO-2024-56789"], Pairs(json));
    }

    [Fact]
    public void Text_Given_As_Content_Value_Is_Read()
    {
        var json = Page("{\"Type\":\"Text\",\"Bounds\":[60,110,440,14],\"Content\":{\"Value\":\"Invoice #: INV-2024-001847\"},\"Confidence\":0.9}");

        Assert.Equal(["Invoice #=INV-2024-001847"], Pairs(json));
    }

    [Fact]
    public void Text_Given_As_A_List_Of_Parts_Is_Read_One_Line_Per_Part()
    {
        var json = Page("{\"Type\":\"Text\",\"Bounds\":[60,110,440,40],\"Content\":[{\"Text\":\"Invoice #: INV-2024-001847\"},{\"Text\":\"PO Number: PO-2024-56789\"}],\"Confidence\":0.9}");

        Assert.Equal(["Invoice #=INV-2024-001847", "Po number=PO-2024-56789"], Pairs(json));
    }

    [Fact]
    public void Page_Numbers_And_Pictures_Still_Give_No_Fields()
    {
        var json = Page(
            "{\"Type\":\"Number\",\"Bounds\":[300,780,40,10],\"Content\":{\"Text\":\"Page: 1\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Image\",\"Bounds\":[10,10,80,40],\"Content\":{\"Text\":\"Logo: ACME\"},\"Confidence\":0.9}");

        Assert.Empty(Pairs(json));
    }

    [Fact]
    public void A_Label_And_Value_Split_Over_Two_Body_Objects_Of_Another_Type_Are_Paired()
    {
        var json = Page(
            "{\"Type\":\"Paragraph\",\"Bounds\":[60,110,80,12],\"Content\":{\"Text\":\"Merchant\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Paragraph\",\"Bounds\":[200,110,90,12],\"Content\":{\"Text\":\"Fresh Mart\"},\"Confidence\":0.9}");

        Assert.Equal(["Merchant=Fresh Mart"], Pairs(json));
    }

    [Fact]
    public void Describe_Lists_Each_Object_Type_Without_Its_Text()
    {
        using var doc = JsonDocument.Parse(Page(
            "{\"Type\":\"Paragraph\",\"Bounds\":[60,110,440,14],\"Content\":{\"Text\":\"Invoice #: INV-1\"}}," +
            "{\"Type\":\"Image\",\"Bounds\":[10,10,80,40]}," +
            "{\"Type\":\"Table\",\"Rows\":[]}"));

        var lines = SyncfusionLayoutFieldExtractor.DescribeObjects(doc.RootElement);

        Assert.Equal(["p1:Paragraph[16 chars, read]", "p1:Image[0 chars, skipped]", "p1:Table[0 chars, table]"], lines);
        Assert.DoesNotContain(lines, l => l.Contains("INV-1"));
    }

    // ---------- Line items written as plain lines (scanned images) ----------

    private const string ScannedInvoiceText =
        "INVOICE\\nTechCore Solutions Inc.\\n123 Innovation Drive, San Francisco, CA 94102\\nPhone: (415) 555-0147 | Email: billing@techcore.com\\n" +
        "Invoice #: INV-2024-001847\\nDate: 12/18/2024\\nDue Date: 01/17/2025\\nPO Number: PO-2024-56789 BILL TO:\\nAcme Corporation\\n456 Business Blvd\\nNew York, NY 10001\\n" +
        "Description Qty Unit Price Amount\\nCloud Server Hosting (12 months) 12 $500.00 $6,000.00\\nSoftware License Bundle 5 $300.00 $1,500.00\\n" +
        "Technical Support Package 1 $2,000.00 $2,000.00\\nSubtotal: $9,500.00\\nTax (8%): $760.00\\nTOTAL DUE: $10,260.00";

    private static List<ExtractedField> ExtractScannedInvoice()
    {
        using var doc = JsonDocument.Parse(Page("{\"Type\":\"Paragraph\",\"Bounds\":[43,252,2363,1798],\"Content\":{\"Text\":\"" + ScannedInvoiceText + "\"},\"Confidence\":0.2}"));
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").ToList();
    }

    [Fact]
    public void Line_Items_Written_As_Plain_Lines_Become_Table_Rows()
    {
        var rows = ExtractScannedInvoice().Where(f => f.TableId is not null).Select(f => $"{f.Name}={f.Value}").ToArray();

        Assert.Equal(
        [
            "Description=Cloud Server Hosting (12 months)", "Qty=12", "Unit price=$500.00", "Amount=$6,000.00",
            "Description=Software License Bundle", "Qty=5", "Unit price=$300.00", "Amount=$1,500.00",
            "Description=Technical Support Package", "Qty=1", "Unit price=$2,000.00", "Amount=$2,000.00",
        ], rows);
    }

    [Fact]
    public void The_Rows_Of_One_Table_Share_One_Table_Id_And_The_Address_And_Totals_Are_Not_Rows()
    {
        var fields = ExtractScannedInvoice();

        Assert.Single(fields.Where(f => f.TableId is not null).Select(f => f.TableId).Distinct());
        Assert.DoesNotContain(fields, f => f.TableId is not null && ((f.Value ?? string.Empty).Contains("94102") || (f.Value ?? string.Empty).Contains("10001") || (f.Value ?? string.Empty).Contains("9,500")));
    }

    [Fact]
    public void A_Heading_From_The_Box_Beside_Is_Not_Glued_Onto_A_Value()
    {
        var po = Assert.Single(ExtractScannedInvoice(), f => f.Name == "Po number");

        Assert.Equal("PO-2024-56789", po.Value);
    }

    [Fact]
    public void The_Key_Value_Lines_Of_The_Scan_Are_Still_Read()
    {
        var pairs = ExtractScannedInvoice().Where(f => f.TableId is null).Select(f => $"{f.Name}={f.Value}").ToArray();

        Assert.Contains("Invoice #=INV-2024-001847", pairs);
        Assert.Contains("Date=12/18/2024", pairs);
        Assert.Contains("Due date=01/17/2025", pairs);
        Assert.Contains("Subtotal=$9,500.00", pairs);
        Assert.Contains("Total due=$10,260.00", pairs);
    }

    [Fact]
    public void Plain_Line_Tables_Are_Not_Read_When_The_Page_Has_A_Real_Grid()
    {
        var json = Page(
            "{\"Type\":\"Text\",\"Bounds\":[10,10,400,40],\"Content\":{\"Text\":\"Description Qty Amount\\nWidget 2 $4.00\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Table\",\"Rows\":[{\"Cells\":[" +
            "{\"RowStart\":0,\"ColStart\":0,\"Content\":{\"Text\":\"Description\"}},{\"RowStart\":0,\"ColStart\":1,\"Content\":{\"Text\":\"Qty\"}},{\"RowStart\":0,\"ColStart\":2,\"Content\":{\"Text\":\"Amount\"}}]}," +
            "{\"Cells\":[{\"RowStart\":1,\"ColStart\":0,\"Content\":{\"Text\":\"Widget\"}},{\"RowStart\":1,\"ColStart\":1,\"Content\":{\"Text\":\"2\"}},{\"RowStart\":1,\"ColStart\":2,\"Content\":{\"Text\":\"$4.00\"}}]}]}");

        // The grid gives the row once; the same lines as plain text are not read as a second table.
        Assert.Equal(["Description=Widget", "Qty=2", "Amount=$4.00"], Pairs(json));
    }

    [Fact]
    public void The_Same_Lines_Reported_Twice_Give_One_Table()
    {
        var json = Page(
            "{\"Type\":\"Text\",\"Bounds\":[10,10,400,40],\"Content\":{\"Text\":\"Description Qty Amount\\nWidget 2 $4.00\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Text\",\"Bounds\":[10,10,400,12],\"Content\":{\"Text\":\"Description Qty Amount\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Text\",\"Bounds\":[10,24,400,12],\"Content\":{\"Text\":\"Widget 2 $4.00\"},\"Confidence\":0.9}");

        Assert.Equal(["Description=Widget", "Qty=2", "Amount=$4.00"], Pairs(json));
    }

    // ---------- A column of labels beside a column of values (passport) ----------

    private const string PassportLabels =
        "Surname:\\nGiven Names:\\nNationality:\\nDate of Birth:\\nPlace of Birth:\\nDate of Issue:\\nDate of Expiry:\\nPassport Number:\\nSex:\\n";

    private const string PassportValues =
        "ROBERT JOHN\\nUNITED STATES OF AMERICA\\n14 MAY 1978\\nLOS ANGELES, CA\\nF [\\n15 JUNE 2019\\n15 JUNE 2029\\nC45678901\\nMALE\\n1.78 M";

    private static readonly string[] PassportPairs =
    [
        "Surname=MITCHELL", "Given names=ROBERT JOHN", "Nationality=UNITED STATES OF AMERICA", "Date of birth=14 MAY 1978",
        "Place of birth=LOS ANGELES, CA", "Date of issue=15 JUNE 2019", "Date of expiry=15 JUNE 2029", "Passport number=C45678901",
        "Sex=MALE", "Height=1.78 M",
    ];

    private static string PassportBlock(string text) =>
        Page("{\"Type\":\"Paragraph\",\"Bounds\":[53,123,1989,2417],\"Content\":{\"Text\":\"UNITED STATES OF AMERICA\\n" + text + "\\nSignature of Bearer:\"},\"Confidence\":0.3}");

    [Fact]
    public void Labels_Then_Values_Are_Paired_In_Order_When_The_Last_Label_Carries_The_First_Value()
    {
        Assert.Equal(PassportPairs, Pairs(PassportBlock(PassportLabels + "Height: MITCHELL\\n" + PassportValues)));
    }

    [Fact]
    public void Labels_Then_Values_Are_Paired_In_Order_When_Every_Label_Is_On_Its_Own_Line()
    {
        Assert.Equal(PassportPairs, Pairs(PassportBlock(PassportLabels + "Height:\\nMITCHELL\\n" + PassportValues)));
    }

    [Fact]
    public void A_Label_Column_With_A_Missing_Value_Is_Not_Guessed()
    {
        var json = Page("{\"Type\":\"Text\",\"Bounds\":[10,10,400,60],\"Content\":{\"Text\":\"Surname:\\nGiven Names:\\nSex:\\nMITCHELL\\nROBERT JOHN\"},\"Confidence\":0.9}");

        Assert.Empty(Pairs(json));
    }

    [Fact]
    public void A_One_Letter_Value_Is_Kept()
    {
        var json = Page("{\"Type\":\"Text\",\"Bounds\":[10,10,400,60],\"Content\":{\"Text\":\"Surname:\\nSex:\\nMITCHELL\\nF\"},\"Confidence\":0.9}");

        Assert.Equal(["Surname=MITCHELL", "Sex=F"], Pairs(json));
    }

    // ---------- A single label with its value on the lines below ----------

    [Fact]
    public void Bill_To_Takes_The_Name_And_Address_Below_It_Even_When_Glued_To_The_Line_Before()
    {
        var billTo = Assert.Single(ExtractScannedInvoice(), f => f.Name == "Bill to");

        Assert.Equal("Acme Corporation, 456 Business Blvd, New York, NY 10001", billTo.Value);
    }

    [Fact]
    public void The_Block_Below_A_Label_Stops_Before_The_Item_Table()
    {
        var fields = ExtractScannedInvoice();

        Assert.DoesNotContain(fields, f => f.TableId is null && (f.Value ?? string.Empty).Contains("Description"));
        Assert.Equal(12, fields.Count(f => f.TableId is not null));
    }

    [Fact]
    public void A_Label_With_Nothing_Below_It_Gives_No_Field()
    {
        var json = Page("{\"Type\":\"Text\",\"Bounds\":[10,10,400,40],\"Content\":{\"Text\":\"Name: Ann\\nSignature of Bearer:\"},\"Confidence\":0.9}");

        Assert.Equal(["Name=Ann"], Pairs(json));
    }
}
