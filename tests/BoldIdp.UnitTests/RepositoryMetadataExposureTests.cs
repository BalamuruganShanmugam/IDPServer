using BoldIdp.Application.MappingProfiles;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class RepositoryMetadataExposureTests
{
    private static DocumentContext Resolved(DocumentStatus status = DocumentStatus.Ready) => new()
    {
        Status = status,
        FileName = "invoice-looking-name.pdf",
        SourceDocumentType = "Passport",
        DocumentType = "Invoice",
        ClassificationConfidence = 0.87m,
        SchemaName = "Invoice Processing",
        SchemaVersion = "1.0"
    };

    private static DocumentContext Unprocessed() => new() { Status = DocumentStatus.Uploaded, FileName = "invoice.pdf", SourceDocumentType = "Invoice" };

    [Fact]
    public void Repository_Dto_Returns_Persisted_Metadata()
    {
        var dto = DocumentMappingProfile.ToRepositoryDto(Resolved());
        Assert.Equal("Invoice", dto.DocumentType);
        Assert.Equal(0.87m, dto.ClassificationConfidence);
        Assert.Equal("Invoice Processing", dto.SchemaName);
        Assert.Equal("1.0", dto.SchemaVersion);
    }

    [Fact]
    public void Inbox_And_Summary_Dtos_Return_Persisted_Metadata()
    {
        var inbox = DocumentMappingProfile.ToInboxItemDto(Resolved());
        Assert.Equal("Invoice", inbox.DocumentType);
        Assert.Equal(0.87m, inbox.ClassificationConfidence);
        Assert.Equal("Invoice Processing", inbox.SchemaName);
        Assert.Equal("1.0", inbox.SchemaVersion);
        var summary = DocumentMappingProfile.ToSummaryDto(Resolved());
        Assert.Equal("Invoice", summary.DocumentType);
        Assert.Equal("Invoice Processing", summary.SchemaName);
        Assert.Equal("1.0", summary.SchemaVersion);
        Assert.Equal(0.87m, summary.ClassificationConfidence);
    }

    [Fact]
    public void Unprocessed_Document_Returns_Null_Metadata_Not_Placeholders()
    {
        var doc = Unprocessed();
        var repo = DocumentMappingProfile.ToRepositoryDto(doc);
        var inbox = DocumentMappingProfile.ToInboxItemDto(doc);
        var summary = DocumentMappingProfile.ToSummaryDto(doc);
        Assert.Null(repo.DocumentType); Assert.Null(repo.ClassificationConfidence); Assert.Null(repo.SchemaName); Assert.Null(repo.SchemaVersion); Assert.Null(repo.Schema);
        Assert.Null(inbox.DocumentType); Assert.Null(inbox.ClassificationConfidence); Assert.Null(inbox.SchemaName); Assert.Null(inbox.SchemaVersion);
        Assert.Null(summary.DocumentType); Assert.Null(summary.ClassificationConfidence); Assert.Null(summary.SchemaName); Assert.Null(summary.SchemaVersion);
    }

    [Fact]
    public void Whitespace_Metadata_Is_Null_Not_Corrected()
    {
        var doc = Unprocessed();
        doc.DocumentType = "  "; doc.SchemaName = "";
        var dto = DocumentMappingProfile.ToRepositoryDto(doc);
        Assert.Null(dto.DocumentType);
        Assert.Null(dto.SchemaName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Schema_Alias_Equals_SchemaName_In_Every_Projection(bool resolved)
    {
        var doc = resolved ? Resolved() : Unprocessed();
        Assert.Equal(DocumentMappingProfile.ToRepositoryDto(doc).SchemaName, DocumentMappingProfile.ToRepositoryDto(doc).Schema);
        var inbox = DocumentMappingProfile.ToInboxItemDto(doc);
        Assert.Equal(inbox.SchemaName, inbox.Schema);
        var summary = DocumentMappingProfile.ToSummaryDto(doc);
        Assert.Equal(summary.SchemaName, summary.Schema);
    }

    [Fact]
    public void Metadata_Ignores_FileName_And_SourceDocumentType()
    {
        var doc = Unprocessed();
        Assert.Null(DocumentMappingProfile.ToRepositoryDto(doc).DocumentType);
        var resolved = Resolved();
        Assert.Equal("Invoice", DocumentMappingProfile.ToRepositoryDto(resolved).DocumentType);
    }

    [Theory]
    [InlineData("Archived", DocumentStatus.Archived, true)]
    [InlineData("Archived", DocumentStatus.Completed, false)]
    [InlineData("Processing", DocumentStatus.Uploaded, true)]
    [InlineData("Processing", DocumentStatus.Processing, true)]
    [InlineData("Processing", DocumentStatus.Ready, false)]
    [InlineData("Processing", DocumentStatus.Archived, false)]
    public void Status_Filters_Keep_Semantics_And_Accept_Archived(string filter, DocumentStatus status, bool expected)
    {
        Assert.Equal(expected, Matches(new DocumentContext { Status = status }, filter));
    }

    private static bool Matches(DocumentContext d, string status)
    {
        var t = typeof(BoldIdp.Application.AssemblyReference).Assembly.GetTypes().Single(x => x.Name == "DocumentInboxSearch");
        return (bool)t.GetMethod("MatchesStatus")!.Invoke(null, new object?[] { d, status })!;
    }
}
