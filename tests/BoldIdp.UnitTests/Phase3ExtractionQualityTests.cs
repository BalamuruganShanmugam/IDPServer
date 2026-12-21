using System.Reflection;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Phase 3 (IDP-EX-002, EX-005, EX-006). The JSON under <c>Fixtures/Extraction</c> is real Syncfusion Smart Data Extractor output (see its README),
/// not hand-written, so these tests check the shapes the extractor actually produces.
/// </summary>
public sealed class Phase3ExtractionQualityTests
{
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Extraction");

    private static JsonDocument Fixture(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, name + ".json")));

    private static List<ExtractedField> Extract(string name)
    {
        using var doc = Fixture(name);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "Syncfusion Smart Data Extraction").ToList();
    }

    private static string[] Pairs(IEnumerable<ExtractedField> fields) => fields.Select(f => $"{f.Name}={f.Value}").ToArray();

    // ---------- IDP-EX-005: key/value pairs ----------

    [Theory]
    [InlineData("claim", new[] { "Claim number=CLM-7788", "Policy number=POL-4521", "Claimant name=Jane Doe", "Date of loss=2026-10-12", "Claim amount=12500.00" })]
    [InlineData("application", new[] { "Applicant name=John Smith", "Date of birth=1985-03-02", "Address=12 Main Street", "Requested amount=250000", "Employer=Globex" })]
    [InlineData("receipt", new[] { "Merchant=Fresh Mart", "Date=2026-11-03", "Subtotal=40.00", "Tax=3.20", "Total=43.20" })]
    public void Key_Value_Forms_Returned_As_Tables_Are_Read_In_Order(string fixture, string[] expected)
    {
        Assert.Equal(expected, Pairs(Extract(fixture)));
    }

    [Fact]
    public void The_Old_Behaviour_Read_Nothing_From_These_Documents()
    {
        // Guards the finding: the same payloads give no fields if only "Type == Text" objects are read, which is what the extractor did before.
        foreach (var fixture in new[] { "claim", "application", "receipt" })
        {
            using var doc = Fixture(fixture);
            var textObjectFields = doc.RootElement.GetProperty("Pages").EnumerateArray()
                .SelectMany(p => p.GetProperty("PageObjects").EnumerateArray())
                .Where(o => o.GetProperty("Type").GetString() == "Text")
                .SelectMany(o => o.GetProperty("Content").GetProperty("Text").GetString()!.Split('\n'))
                .Count(l => l.Contains(':') && l.IndexOf(':') < l.Length - 1);
            Assert.Equal(0, textObjectFields);
            Assert.NotEmpty(Extract(fixture));
        }
    }

    [Fact]
    public void Colon_Text_Lines_Still_Work()
    {
        Assert.Equal(["Date=2026-01-01", "Date=2026-02-02", "Total=5"], Pairs(Extract("dates")));
    }

    [Fact]
    public void A_Heading_Object_Is_Not_Turned_Into_A_Field()
    {
        Assert.DoesNotContain(Extract("claim"), f => f.Value.Contains("INSURANCE", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- IDP-EX-005: tables ----------

    [Fact]
    public void A_Line_Item_Grid_Becomes_One_Field_Per_Cell_Named_By_Its_Column_Header()
    {
        var items = Extract("invoice").Skip(3).Take(12).ToList();

        Assert.Equal(
        [
            "Description=Widget A", "Qty=2", "Unit price=10.00", "Amount=20.00",
            "Description=Widget B", "Qty=1", "Unit price=15.50", "Amount=15.50",
            "Description=Widget A", "Qty=3", "Unit price=10.00", "Amount=30.00"
        ], Pairs(items));
    }

    [Fact]
    public void A_Header_Cell_With_A_Wrong_Column_Span_Does_Not_Hide_The_Next_Column()
    {
        // Real output: the "Qty" header reports ColSpan 2 while the "Price" cell still sits in the next column.
        var po = Extract("po");

        Assert.Equal(
        [
            "Item=Bolt", "Qty=100", "Price=0.10",
            "Item=Nut", "Qty=100", "Price=0.05",
            "Item=Bolt", "Qty=50", "Price=0.10"
        ], Pairs(po.Skip(3)));
    }

    [Fact]
    public void A_Form_Table_And_A_Grid_On_The_Same_Page_Are_Both_Read()
    {
        var po = Extract("po");

        Assert.Equal(["Po number=PO-5521", "Vendor=Initech", "Ship to=Dock 4"], Pairs(po.Take(3)));
        Assert.Equal(12, po.Count);
    }

    [Fact]
    public void Table_Fields_Carry_The_Value_Cell_Position_And_The_Page_Size()
    {
        var field = Extract("claim").First();

        Assert.NotNull(field.LocationMetadata);
        var location = JsonSerializer.Deserialize<LocationMetadata>(field.LocationMetadata!, JsonSerializerOptions.Web)!;
        Assert.Equal(1, location.PageNumber);
        Assert.True(location.Width > 0 && location.Height > 0);
        Assert.Equal((595m, 842m), (location.PageWidth, location.PageHeight));
    }

    // ---------- IDP-EX-005: split label / value ----------

    [Fact]
    public void A_Label_And_Value_In_Separate_Text_Objects_On_One_Line_Are_Paired()
    {
        // Real output lists the value object before the label object; pairing is by position, not listing order.
        Assert.Equal(["Merchant=Fresh Mart"], Pairs(Extract("splitone")));
    }

    [Fact]
    public void Three_Objects_On_One_Line_Are_Not_Guessed_Into_Pairs()
    {
        const string json = """
        {"Pages":[{"PageNumber":1,"Width":600,"Height":800,"PageObjects":[
          {"Type":"Text","Bounds":[10,100,40,10],"Content":{"Text":"Qty"},"Confidence":0.9},
          {"Type":"Text","Bounds":[100,100,40,10],"Content":{"Text":"Price"},"Confidence":0.9},
          {"Type":"Text","Bounds":[200,100,40,10],"Content":{"Text":"Amount"},"Confidence":0.9}]}]}
        """;
        using var doc = JsonDocument.Parse(json);

        Assert.Empty(new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t"));
    }

    // ---------- Tables: footer rows and rows with a missing cell ----------

    private static string Cell(int row, int col, string text) =>
        "{\"Type\":\"td\",\"RowStart\":" + row + ",\"ColStart\":" + col + ",\"ColSpan\":1,\"RowSpan\":1,\"Rect\":[" + (10 + col * 50) + "," + (100 + row * 12)
        + ",40,10],\"Content\":{\"Text\":\"" + text + "\"}}";

    private static string Row(int row, params (int Col, string Text)[] cells) =>
        "{\"Type\":\"tr\",\"Cells\":[" + string.Join(",", cells.Select(c => Cell(row, c.Col, c.Text))) + "]}";

    [Fact]
    public void A_Grid_Skips_Footer_Rows_And_Places_A_Row_With_A_Missing_Cell_By_Column()
    {
        var json = "{\"Pages\":[{\"PageNumber\":1,\"Width\":600,\"Height\":800,\"PageObjects\":[{\"Type\":\"Table\",\"Rows\":["
            + Row(0, (0, "Item"), (1, "Qty"), (2, "Price")) + ","
            + Row(1, (0, "Nut"), (1, "100"), (2, "0.05")) + ","
            + Row(2, (0, "Bolt"), (2, "0.10")) + ","
            + Row(3, (0, "Subtotal"), (2, "15.10")) + ","
            + Row(4, (0, "Total"), (2, "15.10"))
            + "]}]}]}";
        using var doc = JsonDocument.Parse(json);

        var fields = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t");

        Assert.Equal(["Item=Nut", "Qty=100", "Price=0.05", "Item=Bolt", "Price=0.10"], Pairs(fields));
    }

    // ---------- IDP-EX-005: headers and footers ----------

    [Fact]
    public void Header_And_Footer_Objects_Are_Read_And_Page_Numbers_Are_Not_Fields()
    {
        const string json = """
        {"Pages":[{"PageNumber":1,"Width":600,"Height":800,"PageObjects":[
          {"Type":"Header","Bounds":[10,5,200,10],"Content":{"Text":"Policy Number: POL-9"},"Confidence":0.9},
          {"Type":"Footer","Bounds":[10,780,200,10],"Content":{"Text":"Reference: R-7"},"Confidence":0.9},
          {"Type":"Number","Bounds":[300,780,40,10],"Content":{"Text":"page 1 of 2"},"Confidence":0.9}]}]}
        """;
        using var doc = JsonDocument.Parse(json);

        var fields = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t");

        Assert.Equal(["Policy number=POL-9", "Reference=R-7"], Pairs(fields));
    }

    [Fact]
    public void A_Running_Header_Repeated_On_Each_Page_Is_Kept_Once_Per_Page_With_Its_Page_Number()
    {
        var fields = Extract("headerfooter");

        Assert.Equal(["Policy number=POL-9", "Date=2026-11-01", "Reference=R-1", "Policy number=POL-9", "Date=2026-11-02", "Reference=R-2"], Pairs(fields));
        Assert.Equal([1, 1, 1, 2, 2, 2], fields.Select(f => f.PageNumber!.Value));
    }

    // ---------- IDP-EX-006: duplicates ----------

    [Fact]
    public void Repeated_Names_Are_All_Kept_In_Document_Order()
    {
        var fields = Extract("dates");

        Assert.Equal(2, fields.Count(f => f.Name == "Date"));
        Assert.Equal(["2026-01-01", "2026-02-02"], fields.Where(f => f.Name == "Date").Select(f => f.Value));
    }

    [Fact]
    public void The_Same_Line_Reported_Inside_A_Larger_Block_Is_One_Field_Not_Two()
    {
        const string json = """
        {"Pages":[{"PageNumber":1,"Width":600,"Height":800,"PageObjects":[
          {"Type":"Text","Bounds":[10,100,300,40],"Content":{"Text":"Date: 2026-01-01\r\nTotal: 5"},"Confidence":0.9},
          {"Type":"Text","Bounds":[10,100,100,12],"Content":{"Text":"Date: 2026-01-01"},"Confidence":0.9}]}]}
        """;
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(["Date=2026-01-01", "Total=5"], Pairs(new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t")));
    }

    [Fact]
    public void The_Same_Value_Printed_Twice_In_Different_Places_Is_Kept_Twice()
    {
        const string json = """
        {"Pages":[{"PageNumber":1,"Width":600,"Height":800,"PageObjects":[
          {"Type":"Text","Bounds":[10,100,100,12],"Content":{"Text":"Date: 2026-01-01"},"Confidence":0.9},
          {"Type":"Text","Bounds":[10,400,100,12],"Content":{"Text":"Date: 2026-01-01"},"Confidence":0.9}]}]}
        """;
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(2, new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "t").Count);
    }

    [Fact]
    public void Field_Map_Numbers_Repeats_Deterministically_And_Loses_No_Value()
    {
        var fields = new[]
        {
            new ExtractedField { Name = "Date", Value = "A" }, new ExtractedField { Name = "Total", Value = "5" },
            new ExtractedField { Name = "date", Value = "B" }, new ExtractedField { Name = "Date", Value = "C" }
        };

        var map = ExtractedFieldNaming.ToFieldMap(fields);

        Assert.Equal(["Date", "Total", "date (2)", "Date (3)"], map.Keys);
        Assert.Equal(["A", "5", "B", "C"], map.Values);
        Assert.Equal(map.Keys, ExtractedFieldNaming.ToFieldMap(fields).Keys);
    }

    [Fact]
    public void The_Provider_Keeps_Every_Repeated_Field_In_Detailed_Fields_And_Numbers_The_Map()
    {
        var provider = new SyncfusionDocumentExtractionProvider(new NoOcr(), new SyncfusionLayoutFieldExtractor());
        var method = typeof(SyncfusionDocumentExtractionProvider).GetMethod("NormalizeExtractionPayload", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var doc = new DocumentContext { Id = Guid.NewGuid(), FileName = "invoice.pdf", DisplayFileName = "invoice.pdf", ContentType = "application/pdf" };
        var json = File.ReadAllText(Path.Combine(FixtureRoot, "invoice.json"));

        var result = (ExtractionResult)method.Invoke(provider, [doc, json, "Syncfusion Smart Data Extraction", "DataExtractor"])!;

        Assert.Equal(16, result.DetailedFields.Count);
        Assert.Equal(2, result.DetailedFields.Count(f => f.Name == "Description" && f.Value == "Widget A"));
        Assert.Equal("Widget A", result.Fields["Description"]);
        Assert.Equal("Widget B", result.Fields["Description (2)"]);
        Assert.Equal("Widget A", result.Fields["Description (3)"]);
        Assert.Equal(ExtractionOutcome.Real, result.Outcome);
    }

    [Fact]
    public void The_Provider_Keeps_The_Table_Id_Of_Grid_Cells_So_Schema_Matching_Can_Score_Them()
    {
        var provider = new SyncfusionDocumentExtractionProvider(new NoOcr(), new SyncfusionLayoutFieldExtractor());
        var method = typeof(SyncfusionDocumentExtractionProvider).GetMethod("NormalizeExtractionPayload", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var doc = new DocumentContext { Id = Guid.NewGuid(), FileName = "invoice.pdf", DisplayFileName = "invoice.pdf", ContentType = "application/pdf" };
        var json = File.ReadAllText(Path.Combine(FixtureRoot, "invoice.json"));

        var result = (ExtractionResult)method.Invoke(provider, [doc, json, "Syncfusion Smart Data Extraction", "DataExtractor"])!;

        Assert.All(result.DetailedFields.Where(f => f.Name == "Description"), f => Assert.NotNull(f.TableId));
    }

    [Fact]
    public void Persisted_Fields_Round_Trip_With_The_Same_Numbering()
    {
        var extraction = new DocumentExtraction(
            Guid.NewGuid(), "Invoice", "e", "1", 90m, DateTimeOffset.UtcNow,
            [
                new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "Date", FieldValue = "A", Confidence = 90m },
                new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "Date", FieldValue = "B", Confidence = 90m }
            ]);

        var result = ExtractionPersistenceMapper.ToExtractionResult(extraction);

        Assert.Equal(2, result.DetailedFields.Count);
        Assert.Equal("A", result.Fields["Date"]);
        Assert.Equal("B", result.Fields["Date (2)"]);
    }

    // ---------- IDP-EX-002: OCR ----------

    private sealed class NoOcr : IOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            throw new OcrUnavailableException("OCR is not part of this test.");
    }

    private static SyncfusionOcrProvider Ocr(string? tessData = null) =>
        new(Options.Create(new OcrOptions { TessDataPath = tessData }));

    private static DocumentContext Doc(byte[] bytes, string name = "scan.png", string type = "image/png") =>
        new() { Id = Guid.NewGuid(), FileName = name, DisplayFileName = name, ContentType = type, ContentBytes = bytes, ContentLength = bytes.Length };

    [Fact]
    public async Task An_Unreadable_Pdf_Is_Reported_Not_Given_Invented_Text()
    {
        var ex = await Assert.ThrowsAsync<OcrUnavailableException>(() => Ocr().ProcessAsync(Doc(Encoding.ASCII.GetBytes("%PDF-1.4 x"), "a.pdf", "application/pdf")));

        Assert.Contains("OCR failed for 'a.pdf'", ex.Message);
    }

    [Fact]
    public async Task Plain_Text_Is_Not_Passed_Off_As_An_Ocr_Result()
    {
        var ex = await Assert.ThrowsAsync<OcrUnavailableException>(() => Ocr().ProcessAsync(Doc(Encoding.UTF8.GetBytes("Invoice Number: 1"), "a.txt", "text/plain")));

        Assert.Contains("not a supported image", ex.Message);
    }

    [Fact]
    public async Task Empty_Content_Is_Reported_Not_Read_As_A_Blank_Page()
    {
        await Assert.ThrowsAsync<OcrUnavailableException>(() => Ocr().ProcessAsync(Doc([])));
    }

    [Fact]
    public async Task Missing_Language_Data_Is_Reported_With_The_Path_It_Looked_In()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        var ex = await Assert.ThrowsAsync<OcrUnavailableException>(() => Ocr(Path.Combine(Path.GetTempPath(), "no-such-tessdata")).ProcessAsync(Doc(png)));

        Assert.Contains("traineddata", ex.Message);
        Assert.Contains("no-such-tessdata", ex.Message);
    }

    private static byte[] Image(string name) => File.ReadAllBytes(Path.Combine(FixtureRoot, name));

    /// <summary>
    /// Constructing the processor succeeds even when the native engine cannot load; the failure only shows on first use. So the probe runs a real
    /// recognition on the blank image and treats a missing native library as "not available here", and anything else as a real failure.
    /// </summary>
    private static bool NativeOcrAvailable()
    {
        try
        {
            Ocr().ProcessAsync(Doc(Image("blank.png"))).GetAwaiter().GetResult();
            return true;
        }
        catch (OcrUnavailableException ex) when (HasMissingNativeLibrary(ex))
        {
            return false;
        }
    }

    private static bool HasMissingNativeLibrary(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException!)
        {
            if (current is DllNotFoundException or TypeInitializationException)
            {
                return true;
            }

            if (current.InnerException is null)
            {
                return false;
            }
        }

        return false;
    }

    [Fact]
    public async Task A_Scanned_Image_Is_Really_Read_By_The_Ocr_Engine()
    {
        if (!NativeOcrAvailable())
        {
            return; // The native Tesseract libraries are not installed on this machine, so there is nothing real to assert here.
        }


        var result = await Ocr().ProcessAsync(Doc(Image("scan-invoice.png")));

        Assert.Equal(SyncfusionOcrProvider.ProviderName, result.ProviderName);
        Assert.Contains("Invoice Number: INV-2002", result.RawText);
        Assert.Contains("Vendor Name: Initech", result.RawText);
        Assert.Contains("Total Amount: 99.00", result.RawText);
        Assert.DoesNotContain("Content Type:", result.RawText);
        Assert.Equal(0m, result.ConfidenceScore);
    }

    [Fact]
    public async Task A_Blank_Page_Is_An_Empty_Result_Not_A_Failure()
    {
        if (!NativeOcrAvailable())
        {
            return; // The native Tesseract libraries are not installed on this machine, so there is nothing real to assert here.
        }


        var result = await Ocr().ProcessAsync(Doc(Image("blank.png")));

        Assert.Equal(string.Empty, result.RawText);
    }

    [Fact]
    public async Task Bytes_That_Only_Look_Like_An_Image_Fail_Loudly()
    {
        if (!NativeOcrAvailable())
        {
            return; // The native Tesseract libraries are not installed on this machine, so there is nothing real to assert here.
        }

        var truncated = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5 };

        var ex = await Assert.ThrowsAsync<OcrUnavailableException>(() => Ocr().ProcessAsync(Doc(truncated)));

        Assert.Contains("OCR failed", ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public async Task Cancellation_Is_Honoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ocr().ProcessAsync(Doc([1, 2, 3]), cts.Token));
    }

    [Fact]
    public void The_Fixed_Ninety_Eight_Percent_Confidence_And_The_Metadata_Text_Are_Gone()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "BoldIdp.Infrastructure", "SyncfusionOcrProvider.cs"));

        Assert.DoesNotContain("0.98m", source);
        Assert.DoesNotContain("File: {", source);
        Assert.DoesNotContain("Content Type: {", source);
        Assert.Contains("OCRProcessor", source);
    }

    [Fact]
    public async Task When_Ocr_Is_Unavailable_The_Fallback_Says_So_And_Contains_No_Invented_Text()
    {
        var provider = new SyncfusionDocumentExtractionProvider(new NoOcr(), new SyncfusionLayoutFieldExtractor());
        var doc = Doc(Encoding.UTF8.GetBytes("this is not a real pdf"), "bad.pdf", "application/pdf");

        var result = await provider.ProcessAsync(doc);

        Assert.True(result.Metadata.IsFallback);
        Assert.Contains("OCR unavailable", result.Metadata.FailureReason);
        Assert.Equal(ExtractionOutcome.Empty, result.Outcome);
        Assert.All(result.DetailedFields, f => Assert.False(ConfidenceCalculator.IsBusinessField(f.Name)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BoldIdp.Server.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
