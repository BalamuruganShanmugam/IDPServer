using BoldIdp.Application.DTOs;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DocumentLifecycleTests
{
    [Fact]
    public void ToDocumentLifecycleDto_Should_Reflect_Review_Required_State()
    {
        var document = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            DisplayFileName = "invoice.pdf",
            FileName = "invoice.pdf",
            ContentType = "application/pdf",
            ContentLength = 128,
            Status = DocumentStatus.ReviewRequired,
            CurrentStage = ProcessingStage.ExtractionCompleted,
            Progress = 100,
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T12:00:00Z")
        };

        DocumentLifecycleDto lifecycle = DocumentMappingProfile.ToDocumentLifecycleDto(document);

        Assert.Equal(document.Id, lifecycle.DocumentId);
        Assert.Equal("ReviewRequired", lifecycle.Status);
        Assert.Equal("ExtractionCompleted", lifecycle.CurrentStage);
        Assert.Equal(100, lifecycle.Progress);
        Assert.Equal(DateTimeOffset.Parse("2026-10-19T12:00:00Z"), lifecycle.LastUpdatedUtc);
    }
}
