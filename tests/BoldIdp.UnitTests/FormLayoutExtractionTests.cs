using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Cases from the December sample set (contract_01-03, the lease form, ID_Card.pdf, the passport card, the insurance claim): values that still
/// held the next box's pair, labels printed above their values, blanks of an unfilled form, wrapped values, and highlights that covered a whole
/// block or table cell instead of the value's words.
/// </summary>
public sealed class FormLayoutExtractionTests
{
    private static string[] Pairs(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "Syncfusion Smart Data Extraction").Select(f => $"{f.Name}={f.Value}").ToArray();
    }

    private static IReadOnlyCollection<ExtractedField> Fields(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "Syncfusion Smart Data Extraction");
    }

    private static string Page(string objects) => "{\"Pages\":[{\"PageNumber\":1,\"Width\":600,\"Height\":800,\"PageObjects\":[" + objects + "]}]}";

    private static string Text(string text, decimal x, decimal y, decimal w = 300, decimal h = 14, string type = "Text") =>
        "{\"Type\":\"" + type + "\",\"Bounds\":[" + x + "," + y + "," + w + "," + h + "],\"Content\":{\"Text\":" + JsonSerializer.Serialize(text) + "},\"Confidence\":0.9}";

    /// <summary>A cell in the shape of real output (see Fixtures/Extraction/claim.json).</summary>
    private static string Cell(int row, int col, string text, decimal x) =>
        "{\"Type\":\"td\",\"Rect\":[" + x + "," + (100 + row * 20) + ",140,18],\"RowSpan\":1,\"ColSpan\":1,\"RowStart\":" + row + ",\"ColStart\":" + col +
        ",\"Content\":{\"Text\":" + JsonSerializer.Serialize(text) + "}}";

    // ---- contract_01 / contract_03: the next box's pair inside a value --------------------------------------------------------------------

    [Fact]
    public void A_Table_Cell_Value_That_Holds_The_Next_Boxs_Pair_Is_Split_Into_Two_Fields()
    {
        var table = "{\"Type\":\"Table\",\"Bounds\":[40,100,520,40],\"Rows\":[{\"Cells\":[" +
                    Cell(0, 0, "Contract No:", 40) + "," + Cell(0, 1, "NDA-2024-7756 Effective Date: 11/15/2024", 180) + "]},{\"Cells\":[" +
                    Cell(1, 0, "Agreement Type:", 40) + "," + Cell(1, 1, "Mutual / Bilateral Term: 3 Years", 180) + "]}],\"Confidence\":0.9}";

        var pairs = Pairs(Page(table));

        Assert.Contains("Contract no=NDA-2024-7756", pairs);
        Assert.Contains("Effective date=11/15/2024", pairs);
        Assert.Contains("Agreement type=Mutual / Bilateral", pairs);
        Assert.Contains("Term=3 Years", pairs);
        Assert.DoesNotContain(pairs, p => p.Contains("Effective Date:", StringComparison.Ordinal) || p.Contains("Term:", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_Boxes_On_One_Line_Of_A_Block_Are_Two_Fields()
    {
        var json = Page(Text("Contract No: CTR-2024-0098 Effective Date: 01/02/2025\nAgreement Type: Fixed-Term Services Term: 24 Months", 40, 100, 520, 30));

        Assert.Equal(["Contract no=CTR-2024-0098", "Effective date=01/02/2025", "Agreement type=Fixed-Term Services", "Term=24 Months"], Pairs(json));
    }

    [Fact]
    public void The_Ocr_Text_Fallback_Reads_Lines_Like_The_Extractor()
    {
        var pairs = SyncfusionLayoutFieldExtractor.ReadTextPairs("Contract No: NDA-2024-7756 Effective Date: 11/15/2024\nAgreement Type: Mutual / Bilateral Term: 3 Years\nPhone: Email:");

        Assert.Equal([("Contract no", "NDA-2024-7756"), ("Effective date", "11/15/2024"), ("Agreement type", "Mutual / Bilateral"), ("Term", "3 Years")], pairs);
    }

    // ---- id_document_02 (passport card): labels printed above their values -------------------------------------------------------------

    [Fact]
    public void Labels_Printed_Above_Their_Values_In_Two_Columns_Are_Paired_Down_Each_Column()
    {
        string Label(string t, decimal x, decimal y) => Text(t, x, y, 120, 9);
        string Value(string t, decimal x, decimal y) => Text(t, x, y, 150, 16);
        var json = Page(string.Join(",",
            Label("PASSPORT NO.", 345, 130), Value("C03855219", 345, 142), Label("PLACE OF BIRTH", 810, 130), Value("NEBRASKA, USA", 810, 142),
            Label("SURNAME", 345, 177), Value("CARPENTER", 345, 189), Label("DATE OF ISSUE", 810, 177), Value("10 MAR 2021", 810, 189),
            Label("GIVEN NAME", 345, 224), Value("LINDA KAY", 345, 236), Label("DATE OF EXPIRY", 810, 224), Value("09 MAR 2031", 810, 236),
            Label("NATIONALITY", 345, 271), Value("USA", 345, 283), Label("AUTHORITY", 810, 271), Value("U.S. DEPT OF STATE", 810, 283),
            Label("SEX", 345, 365), Value("F", 345, 377), Label("TYPE", 810, 365), Value("C", 810, 377)));

        var pairs = Pairs(json);

        Assert.Contains("Surname=CARPENTER", pairs);
        Assert.Contains("Given name=LINDA KAY", pairs);
        Assert.Contains("Nationality=USA", pairs);
        Assert.Contains("Date of issue=10 MAR 2021", pairs);
        Assert.Contains("Authority=U.S. DEPT OF STATE", pairs);
        Assert.Contains("Sex=F", pairs);
        Assert.DoesNotContain(pairs, p => p.EndsWith("=DATE OF ISSUE", StringComparison.Ordinal) || p.EndsWith("=AUTHORITY", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Heading_Over_Body_Text_Is_Not_A_Stacked_Label()
    {
        // "PARTY A (Service Provider)" is larger than the lines under it: a heading, not a caption.
        var json = Page(string.Join(",",
            Text("PARTY A (Service Provider)", 60, 200, 250, 14), Text("Vertex Consulting LLC", 60, 218, 200, 12),
            Text("500 Enterprise Dr, Dallas, TX 75201", 60, 234, 230, 10)));

        Assert.Empty(Pairs(json));
    }

    [Fact]
    public void A_Single_Caption_Over_A_Value_Is_Not_Paired_On_Its_Own()
    {
        var json = Page(Text("PHOTO", 100, 300, 40, 9) + "," + Text("L. Carpenter", 100, 312, 90, 14));

        Assert.Empty(Pairs(json));
    }

    // ---- the lease form: blanks, label-only values, sentences ending in a colon, wrapped values ----------------------------------------

    [Fact]
    public void Blanks_Of_An_Unfilled_Form_Give_No_Value()
    {
        var json = Page(Text("Landlord / Property Owner:____________________\nPhone:______________ Email:_______________\nPhone: Email:\nDate: ___/___/____", 40, 100, 520, 60));

        Assert.Empty(Pairs(json));
    }

    [Fact]
    public void A_Sentence_Ending_In_A_Colon_Is_Kept_Whole()
    {
        var json = Page(Text("EMERGENCY CONTACT DETAILS: In case of emergency, please provide a contact:", 40, 100, 520, 14));

        Assert.Equal(["Emergency contact details=In case of emergency, please provide a contact:"], Pairs(json));
    }

    [Fact]
    public void A_Heading_Glued_After_A_Value_Is_Still_Removed()
    {
        Assert.Equal(["Po number=PO-2024-56789"], Pairs(Page(Text("PO Number: PO-2024-56789 BILL TO:", 40, 100))));
    }

    [Fact]
    public void A_Value_That_Wraps_Inside_A_Block_Continues_On_The_Next_Line()
    {
        var json = Page(Text(
            "DEPOSIT: A security deposit of $ ___________ is payable by the Tenant prior to move-in. This\n" +
            "deposit shall be held in accordance with applicable state laws regarding rental deposits.\n" +
            "TENANT(S): The Landlord agrees to let the following rental property:\n" +
            "Full Address: 12 Main St", 40, 100, 520, 60));

        Assert.Equal(
            ["Deposit=A security deposit of $ is payable by the Tenant prior to move-in. This deposit shall be held in accordance with applicable state laws regarding rental deposits.",
             "Tenant(s)=The Landlord agrees to let the following rental property:", "Full address=12 Main St"],
            Pairs(json));
    }

    [Fact]
    public void A_Value_Ending_In_A_Comma_Continues_But_A_New_Item_Does_Not()
    {
        var json = Page(Text("Address: 45 Lake View Street,\nBengaluru, Karnataka 560001\nCountry: India\nNote: Paid in full.\nThank you", 40, 100, 300, 70));

        Assert.Equal(["Address=45 Lake View Street, Bengaluru, Karnataka 560001", "Country=India", "Note=Paid in full."], Pairs(json));
    }

    [Fact]
    public void A_Value_Wraps_Into_The_Line_Object_Below_And_Its_Highlight_Grows()
    {
        var json = Page(
            Text("DEPOSIT: A security deposit is payable by the Tenant prior to move-in. This", 40, 100, 500, 14) + "," +
            Text("deposit shall be held in accordance with state laws.", 40, 117, 420, 14) + "," +
            Text("TENANT(S): The Landlord agrees to let the property.", 40, 150, 400, 14));

        var deposit = Fields(json).Single(f => f.Name == "Deposit");

        Assert.Equal("A security deposit is payable by the Tenant prior to move-in. This deposit shall be held in accordance with state laws.", deposit.Value);
        var box = JsonSerializer.Deserialize<LocationMetadata>(deposit.LocationMetadata!)!;
        Assert.Equal((40m, 100m, 500m, 31m), (box.X, box.Y, box.Width, box.Height));
    }

    // ---- ID card / claim: short number lines classed as page numbers --------------------------------------------------------------------

    [Fact]
    public void A_Label_And_Value_In_A_Number_Object_Is_Read_But_A_Page_Number_Is_Not()
    {
        var json = Page(
            Text("ID Number: ID-2026-001245", 218, 147, 120, 14, "Number") + "," +
            Text("Time of Incident: 10:30AM", 400, 300, 140, 14, "Number") + "," +
            Text("Page: 1", 300, 780, 40, 10, "Number") + "," +
            Text("page 1 of 2", 300, 790, 40, 10, "Number"));

        Assert.Equal(["Id number=ID-2026-001245", "Time of incident=10:30AM"], Pairs(json));
    }

    // ---- highlights: the value's own words -------------------------------------------------------------------------------------------

    private static string Location(decimal x, decimal y, decimal w, decimal h, decimal pageWidth = 600m, decimal pageHeight = 800m) =>
        JsonSerializer.Serialize(new LocationMetadata { PageNumber = 1, X = x, Y = y, Width = w, Height = h, PageWidth = pageWidth, PageHeight = pageHeight });

    private static LocationMetadata Box(ExtractedField f) => JsonSerializer.Deserialize<LocationMetadata>(f.LocationMetadata!)!;

    private static OcrTextLine Line(string text, decimal y, params (string Text, decimal X, decimal W)[] words) =>
        new(1, text, words[0].X, y, words[^1].X + words[^1].W - words[0].X, 12, 600, 800, words.Select(w => new OcrTextWord(w.Text, w.X, y, w.W, 12)).ToList());

    private static readonly OcrTextLine ContractLine = Line("Contract No: EMP-2024-4471 Effective Date: 12/20/2024", 140,
        ("Contract", 47, 50), ("No:", 100, 20), ("EMP-2024-4471", 135, 70), ("Effective", 450, 50), ("Date:", 503, 30), ("12/20/2024", 545, 50));

    [Fact]
    public void A_Wide_Table_Cell_Is_Narrowed_To_The_Values_Words()
    {
        // The value cell runs from 124 to 332; the value itself is 135-205.
        var field = new ExtractedField { Name = "Contract no", Value = "EMP-2024-4471", PageNumber = 1, LocationMetadata = Location(124, 136, 208, 20) };

        Assert.Equal(1, OcrLineLocator.Refine([field], [ContractLine]));

        var box = Box(field);
        Assert.Equal((135m, 140m, 70m, 12m), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void A_Field_In_A_Page_Sized_Block_Gets_Its_Own_Words_Not_The_Line()
    {
        var field = new ExtractedField { Name = "Effective date", Value = "12/20/2024", PageNumber = 1, LocationMetadata = Location(20, 20, 560, 760) };

        OcrLineLocator.Refine([field], [ContractLine]);

        // The highlight covers the field's label and value ("Effective Date: 12/20/2024"), not the rest of the line.
        var box = Box(field);
        Assert.Equal((450m, 140m, 145m, 12m), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void A_Repeated_Value_Takes_The_Occurrence_By_Its_Label()
    {
        var lines = new[]
        {
            Line("NATIONALITY", 271, ("NATIONALITY", 345, 80)),
            Line("USA", 283, ("USA", 345, 30)),
            Line("CODE", 330, ("CODE", 345, 40)),
            Line("USA", 342, ("USA", 345, 30)),
        };
        var block = Location(300, 250, 200, 120);
        var nationality = new ExtractedField { Name = "Nationality", Value = "USA", PageNumber = 1, LocationMetadata = block };
        var code = new ExtractedField { Name = "Code", Value = "USA", PageNumber = 1, LocationMetadata = block };

        OcrLineLocator.Refine([nationality, code], lines);

        Assert.Equal(283m, Box(nationality).Y);
        Assert.Equal(342m, Box(code).Y);
    }

    [Fact]
    public void A_Wrapped_Value_Covers_Its_Words_On_Both_Lines()
    {
        var lines = new[]
        {
            Line("Address: 45 Lake View Street,", 477, ("Address:", 108, 40), ("45", 150, 12), ("Lake", 165, 22), ("View", 190, 22), ("Street,", 215, 30)),
            Line("Bengaluru, Karnataka 560001", 497, ("Bengaluru,", 108, 50), ("Karnataka", 161, 45), ("560001", 209, 30)),
        };
        var field = new ExtractedField { Name = "Address", Value = "45 Lake View Street, Bengaluru, Karnataka 560001", PageNumber = 1, LocationMetadata = Location(88, 408, 480, 230) };

        OcrLineLocator.Refine([field], lines);

        var box = Box(field);
        Assert.Equal((108m, 477m, 137m, 32m), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void Lines_Without_Words_Keep_The_Earlier_Line_Matching()
    {
        var lines = new[]
        {
            new OcrTextLine(1, "Invoice #: INV-1", 160, 300, 420, 30, 600, 800),
            new OcrTextLine(1, "Date: 12/18/2024", 160, 340, 260, 30, 600, 800),
        };
        var field = new ExtractedField { Name = "Invoice #", Value = "INV-1", PageNumber = 1, LocationMetadata = Location(40, 250, 500, 200) };

        OcrLineLocator.Refine([field], lines);

        Assert.Equal((160m, 300m, 420m, 30m), (Box(field).X, Box(field).Y, Box(field).Width, Box(field).Height));
    }
}
