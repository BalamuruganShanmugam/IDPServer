using BoldIdp.Application.Processing;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Empty and blank documents fail with a clear reason; anything with readable text continues as before.</summary>
public sealed class DocumentContentCheckTests
{
    private static readonly byte[] Pdf = "%PDF-1.7\n"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static NormalizedPageInfo[] Pages(int count) => Enumerable.Range(1, count).Select(n => new NormalizedPageInfo(n, 612, 792)).ToArray();

    // A blank page as the extractor returns it: the page, often an empty image on it, and no text.
    private static DocumentContext Document(byte[] bytes, int pages, string? text = null, string? ocrText = null, ExtractionResultMetadata? metadata = null,
        NormalizedPageObject[]? objects = null, NormalizedField[]? fields = null) => new()
        {
            ContentBytes = bytes,
            OcrResult = ocrText is null ? null : new OcrResult { RawText = ocrText },
            ExtractionResult = new ExtractionResult
            {
                Normalized = new NormalizedExtractionResult(text, fields, null, null, null,
                objects ?? [new NormalizedPageObject("Image", 1, null, [0, 0, 612, 792], null)], null, null, Pages(pages)),
                Metadata = metadata ?? ExtractionResultMetadata.Real,
            },
        };

    [Fact]
    public void An_empty_file_fails_as_empty()
    {
        Assert.Equal(DocumentContentCheck.EmptyDocumentReason, DocumentContentCheck.FailureReason(Document([], 0)));
    }

    [Fact]
    public void A_PDF_with_no_pages_fails_as_empty()
    {
        Assert.Equal(DocumentContentCheck.EmptyDocumentReason, DocumentContentCheck.FailureReason(Document(Pdf, 0, objects: [])));
    }

    [Fact]
    public void One_blank_page_fails_with_no_readable_content()
    {
        Assert.Equal(DocumentContentCheck.BlankPageReason, DocumentContentCheck.FailureReason(Document(Pdf, 1)));
    }

    [Fact]
    public void Several_blank_pages_fail_as_all_pages_blank()
    {
        Assert.Equal(DocumentContentCheck.AllPagesBlankReason, DocumentContentCheck.FailureReason(Document(Pdf, 3)));
    }

    [Fact]
    public void A_blank_image_fails_as_an_image_with_no_readable_content()
    {
        Assert.Equal(DocumentContentCheck.BlankImageReason, DocumentContentCheck.FailureReason(Document(Png, 1)));
    }

    [Fact]
    public void An_empty_scanned_page_that_OCRs_to_a_stray_mark_still_fails()
    {
        Assert.Equal(DocumentContentCheck.BlankPageReason, DocumentContentCheck.FailureReason(Document(Pdf, 1, text: " | ", ocrText: "l")));
    }

    [Theory]
    [InlineData("Invoice Number INV-1", null)]  // text layer
    [InlineData(null, "TOTAL 120.00")]          // scanned page read by OCR
    public void A_document_with_readable_text_continues(string? text, string? ocrText)
    {
        Assert.Null(DocumentContentCheck.FailureReason(Document(Pdf, 2, text, ocrText)));
    }

    [Fact]
    public void Blank_pages_next_to_a_page_with_text_continue()
    {
        var objects = new[] { new NormalizedPageObject("Image", 1, null, null, null), new NormalizedPageObject("Line", 2, "Receipt No 42", null, null) };
        Assert.Null(DocumentContentCheck.FailureReason(Document(Pdf, 3, objects: objects)));
    }

    [Fact]
    public void Extracted_field_values_count_as_content()
    {
        Assert.Null(DocumentContentCheck.FailureReason(Document(Png, 1, fields: [new NormalizedField("Total", "99", 0.9m)])));
    }

    [Fact]
    public void An_extractor_failure_is_left_to_the_existing_handling()
    {
        // An unreadable or corrupted file makes the extractor fail; that is not judged as blank here.
        var failed = ExtractionResultMetadata.Fallback(ExtractionSource.MetadataOnly, "PdfException: Invalid cross reference table", "PdfException");
        Assert.Null(DocumentContentCheck.FailureReason(Document(Pdf, 0, metadata: failed)));
    }

    [Fact]
    public void An_extractor_that_ran_but_returned_nothing_is_judged()
    {
        var noOutput = ExtractionResultMetadata.Fallback(ExtractionSource.MetadataOnly, "NoOutput; OCR unavailable: no text");
        Assert.Equal(DocumentContentCheck.BlankPageReason, DocumentContentCheck.FailureReason(Document(Pdf, 0, metadata: noOutput)));
    }
}
