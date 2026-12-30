using BoldIdp.Application.Documents;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Contracts.Documents;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>The server accepts PDF, PNG and JPEG only.</summary>
public sealed class SupportedFileTypesTests
{
    [Theory]
    [InlineData("a.pdf", "application/pdf", true)]
    [InlineData("a.png", "image/png", true)]
    [InlineData("a.jpg", "image/jpeg", true)]
    [InlineData("a.JPEG", "image/jpeg", true)]
    [InlineData("a.tif", "image/tiff", false)]
    [InlineData("a.tiff", "image/tiff", false)]
    [InlineData("a.doc", "application/msword", false)]
    [InlineData("a.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", false)]
    [InlineData("a.pdf", "image/tiff", false)]
    public void Upload_accepts_only_pdf_png_and_jpeg(string name, string contentType, bool accepted)
    {
        var request = new UploadDocumentRequest { FileName = name, ContentType = contentType, ContentBytes = [1] };

        Assert.Equal(accepted, new UploadDocumentCommandValidator().Validate(new UploadDocumentCommand(request)).IsValid);
    }

    [Theory]
    [InlineData("a.pdf", "application/pdf")]
    [InlineData("a.PNG", "image/png")]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.jpeg", "image/jpeg")]
    [InlineData("a.tif", null)]
    [InlineData("a.tiff", null)]
    [InlineData("a.doc", null)]
    [InlineData("a.docx", null)]
    [InlineData("a.gif", null)]
    [InlineData("a.bmp", null)]
    public void Email_attachments_of_other_types_are_not_imported(string name, string? expected) =>
        Assert.Equal(expected, EmailIntakeFilter.ContentTypeFor(name));

    [Fact]
    public void A_saved_email_source_with_retired_types_keeps_its_other_types()
    {
        var config = EmailSourceConfig.TryParse("""{"fileTypes":["pdf",".TIFF","tif","docx","doc","jpg"]}""");

        Assert.Equal(["pdf", "jpg"], config!.FileTypes);
    }

    [Fact]
    public void A_type_that_was_never_supported_is_still_reported()
    {
        var config = EmailSourceConfig.TryParse("""{"fileTypes":["pdf","xlsx"]}""");

        Assert.Contains(config!.Validate(string.Empty), e => e.Contains("Unsupported file types: xlsx", StringComparison.Ordinal));
    }
}
