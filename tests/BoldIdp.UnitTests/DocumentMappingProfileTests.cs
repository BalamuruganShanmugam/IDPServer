using BoldIdp.Application.MappingProfiles;
using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using BoldIdp.SharedKernel;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DocumentMappingProfileTests
{
    [Fact]
    public void ToExtractionDto_Should_Map_Field_Metrics_And_Metadata()
    {
        var document = new DocumentContext(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            "InsuranceClaim.pdf",
            "application/pdf",
            1024,
            "ClaimsPortal",
            "InsuranceClaim",
            "user-1",
            "InsuranceClaim.pdf",
            1,
            ProcessingStage.ExtractionCompleted)
        {
            DocumentType = "InsuranceClaim",
            Status = DocumentStatus.Processing,
            Progress = 85,
            ExtractionResult = new ExtractionResult(
                Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                ExtractionEngineNames.SyncfusionSmartDataExtraction,
                new Dictionary<string, string>
                {
                    ["Claim Number"] = "CLM-1001",
                    ["Policy Number"] = "POL-2002",
                    ["Loss Date"] = "2026-10-01"
                },
                new[]
                {
                    new ExtractedField { Name = "Claim Number", Value = "CLM-1001", Confidence = 0.995m, PageNumber = 1, Source = "OCR" },
                    new ExtractedField { Name = "Policy Number", Value = "POL-2002", Confidence = 0.85m, PageNumber = 1, Source = "Table" },
                    new ExtractedField { Name = "Loss Date", Value = "2026-10-01", Confidence = 0.72m, PageNumber = 2, Source = "OCR" }
                })
            {
                ProcessedAtUtc = DateTimeOffset.Parse("2026-10-15T10:00:00Z")
            }
        };

        var dto = DocumentMappingProfile.ToExtractionDto(document);

        Assert.Equal(document.Id, dto.DocumentId);
        Assert.Equal("InsuranceClaim.pdf", dto.DocumentName);
        Assert.Equal("InsuranceClaim", dto.DocumentType);
        Assert.Equal("Processing", dto.DocumentStatus);
        Assert.Equal("ExtractionCompleted", dto.CurrentStage);
        Assert.Equal(85, dto.Progress);
        Assert.Equal(85.5d, dto.OverallConfidence);
        Assert.Equal(3, dto.TotalFields);
        Assert.Equal(1, dto.HighConfidenceFields);
        Assert.Equal(1, dto.MediumConfidenceFields);
        Assert.Equal(1, dto.LowConfidenceFields);
        Assert.Equal(ExtractionEngineNames.SyncfusionSmartDataExtraction, dto.ExtractionEngine);
        Assert.Equal(ExtractionEngineNames.SyncfusionSmartDataExtractionVersion, dto.ExtractionVersion);
        Assert.Equal(3, dto.Fields.Count);
        Assert.Equal("Claim Number", dto.Fields[0].FieldName);
        Assert.Equal("Policy Number", dto.Fields[1].FieldName);
        Assert.Equal("Loss Date", dto.Fields[2].FieldName);
        Assert.Equal(99.5d, dto.Fields[0].Confidence);
        Assert.Equal("Validated", dto.Fields[0].ValidationStatus);
        Assert.Equal("PendingReview", dto.Fields[1].ValidationStatus);
        Assert.Equal("NeedsReview", dto.Fields[2].ValidationStatus);
        Assert.NotEmpty(dto.Fields[0].Metadata);
    }

    [Fact]
    public void AddAudit_Should_Persist_CorrelationId()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12);

        document.AddAudit("ExtractionViewed", "user-42", "corr-42");

        var entry = Assert.Single(document.AuditTrail);
        Assert.Equal(document.Id, entry.DocumentId);
        Assert.Equal("ExtractionViewed", entry.Action);
        Assert.Equal("user-42", entry.Actor);
        Assert.Equal("corr-42", entry.CorrelationId);
        Assert.NotEqual(default, entry.CreatedAtUtc);
    }

    [Fact]
    public void ToExtractionDto_Should_Return_Empty_State_When_No_Extraction_Result_Exists()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12)
        {
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.ExtractionProcessing,
            Progress = 75
        };

        var dto = DocumentMappingProfile.ToExtractionDto(document);

        Assert.Equal(0, dto.TotalFields);
        Assert.Empty(dto.Fields);
        Assert.Equal(0d, dto.OverallConfidence);
        Assert.Equal(0, dto.HighConfidenceFields);
        Assert.Equal(0, dto.MediumConfidenceFields);
        Assert.Equal(0, dto.LowConfidenceFields);
    }

    [Fact]
    public void ToViewerMetadataDto_Should_Offer_View_And_Download_For_A_File_Held_Only_In_Storage()
    {
        var document = new DocumentContext { Id = Guid.NewGuid(), FileName = "Invoice.pdf", ContentType = "application/pdf", StoragePath = "documents/invoice.pdf" };

        Assert.Contains("View", DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: true).AvailableActions);
        Assert.Contains("Download", DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: true).AvailableActions);
        Assert.DoesNotContain("Download", DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: false).AvailableActions);
    }

    [Fact]
    public void ToViewerMetadataDto_Should_Map_Lifecycle_Content_And_Actions()
    {
        var document = new DocumentContext(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "Invoice.pdf", "application/pdf", 2048, "Portal", "Invoice", "user-2", "Invoice.pdf", 2, ProcessingStage.Completed)
        {
            DocumentType = "Invoice",
            Status = DocumentStatus.Completed,
            Progress = 100,
            ContentBytes = "Invoice Number: INV-2001"u8.ToArray(),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-15T12:00:00Z")
        };

        var dto = DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: true);

        Assert.Equal(document.Id, dto.DocumentId);
        Assert.Equal(document.TenantId, dto.TenantId);
        Assert.Equal("Invoice.pdf", dto.DocumentName);
        Assert.Equal("Invoice.pdf", dto.DisplayFileName);
        Assert.Equal("Invoice", dto.DocumentType);
        Assert.Equal("Completed", dto.DocumentStatus);
        Assert.Equal("Completed", dto.CurrentStage);
        Assert.Equal(100, dto.Progress);
        Assert.True(dto.CanOpen);
        Assert.True(dto.CanDownload);
        Assert.Contains("Download", dto.AvailableActions);
        Assert.Contains("NavigateExtraction", dto.AvailableActions);
        Assert.EndsWith("/file", dto.ViewerUrl);
        Assert.Contains("download=true", dto.DownloadUrl);
    }


    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/tiff", false)]
    [InlineData("application/pdf", false)]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false)]
    public void ToViewerMetadataDto_Should_Expose_Viewer_Document_Url_And_Conversion_Flag(string contentType, bool converted)
    {
        var document = new DocumentContext(Guid.NewGuid(), "scan", contentType, 10, "Portal", "Invoice", "user-2", "scan", 1, ProcessingStage.Completed)
        {
            ContentBytes = [1, 2, 3]
        };

        var dto = DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: true);

        Assert.Equal(converted, dto.IsConvertedToPdf);
        Assert.Equal(dto.ViewerUrl, dto.ViewerDocumentUrl);
        Assert.False(string.IsNullOrWhiteSpace(dto.ViewerDocumentUrl));
    }

    [Fact]
    public void ToViewerMetadataDto_Should_Map_Persisted_Metadata_And_Null_When_Missing()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12)
        {
            DocumentType = "Invoice",
            ClassificationConfidence = 0.87m,
            SchemaName = "InvoiceSchema",
            SchemaVersion = "1.0"
        };

        var dto = DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: false);

        Assert.Equal("Invoice", dto.DocumentType);
        Assert.Equal(0.87m, dto.ClassificationConfidence);
        Assert.Equal("InvoiceSchema", dto.SchemaName);
        Assert.Equal("1.0", dto.SchemaVersion);
    }

    [Fact]
    public void ToViewerMetadataDto_Should_Return_Null_Metadata_When_Not_Persisted()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12);

        var dto = DocumentMappingProfile.ToViewerMetadataDto(document, canDownload: true);

        Assert.Null(dto.DocumentType);
        Assert.Null(dto.ClassificationConfidence);
        Assert.Null(dto.SchemaName);
        Assert.Null(dto.SchemaVersion);
    }

    [Fact]
    public void ToClassificationSummaryDto_Should_Use_Persisted_Metadata()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12)
        {
            DocumentType = "Invoice",
            ClassificationConfidence = 0.92m,
            SchemaName = "InvoiceSchema",
            SchemaVersion = "1.0",
            ClassificationResult = new ClassificationResult(Guid.NewGuid(), "Unexpected", 0.11m, "Model", "1.0", "Completed", new[] { "Unexpected" })
            {
                ClassificationConfidence = 0.11m,
                MatchedSchema = "UnexpectedSchema"
            }
        };

        var dto = DocumentMappingProfile.ToClassificationSummaryDto(document);

        Assert.Equal("Invoice", dto.DocumentType);
        Assert.Equal(0.92m, dto.ClassificationConfidence);
        Assert.Equal("InvoiceSchema", dto.SchemaName);
        Assert.Equal("1.0", dto.SchemaVersion);
        Assert.Equal(0.92d, dto.Confidence);
    }

    [Fact]
    public void ToViewerWorkspaceDto_Should_Map_Highlights_And_Summary()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12)
        {
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.ExtractionCompleted,
            Progress = 85,
            ContentBytes = "Claim Number: CLM-1\nLoss Date: 2026-10-10"u8.ToArray(),
            ExtractionResult = new ExtractionResult(
                Guid.NewGuid(),
                ExtractionEngineNames.SyncfusionSmartDataExtraction,
                new Dictionary<string, string>
                {
                    ["Claim Number"] = "CLM-1",
                    ["Loss Date"] = "2026-10-10"
                },
                new[]
                {
                    new ExtractedField { Name = "Claim Number", Value = "CLM-1", Confidence = 0.95m, PageNumber = 1, Source = "OCR" },
                    new ExtractedField { Name = "Loss Date", Value = "2026-10-10", Confidence = 0.70m, PageNumber = 2, Source = "OCR" }
                })
        };

        var dto = DocumentMappingProfile.ToViewerWorkspaceDto(document, canDownload: false);

        Assert.Equal(document.Id, dto.Summary.DocumentId);
        Assert.Equal(2, dto.Summary.HighlightCount);
        Assert.Equal(1, dto.Summary.HighConfidenceHighlights);
        Assert.Equal(0, dto.Summary.MediumConfidenceHighlights);
        Assert.Equal(1, dto.Summary.LowConfidenceHighlights);
        Assert.True(dto.Summary.HasContent);
        var highlights = dto.Highlights.ToArray();
        Assert.Equal(2, highlights.Length);
        Assert.Equal("HighConfidence", highlights[0].HighlightClass);
        Assert.Equal("LowConfidence", highlights[1].HighlightClass);
        Assert.Contains("Open", dto.AvailableActions);
    }

    [Fact]
    public void ToInboxItemDto_Should_Map_Business_Status_Assignment_And_Source()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12, "Email", "Invoice", "user-3", "sample.pdf", 1, ProcessingStage.InReview)
        {
            DocumentType = "Invoice",
            Status = DocumentStatus.ReviewRequired,
            Progress = 90,
            ExtractionResult = new ExtractionResult(
                Guid.NewGuid(),
                ExtractionEngineNames.SyncfusionSmartDataExtraction,
                new Dictionary<string, string>(),
                new[] { new ExtractedField { Name = "Total", Value = "42", Confidence = 0.88m, PageNumber = 1, Source = "OCR" } }),
            ReviewAssignment = new DocumentReviewAssignment
            {
                DocumentId = Guid.NewGuid(),
                AssignedUserId = "reviewer-1",
                AssignedDate = DateTimeOffset.Parse("2026-10-16T08:00:00Z"),
                DueDate = DateTimeOffset.Parse("2026-10-20T08:00:00Z"),
                Priority = 2,
                ReviewStatus = ReviewStatus.InReview
            }
        };

        var dto = DocumentMappingProfile.ToInboxItemDto(document);

        Assert.Equal(document.Id, dto.DocumentId);
        Assert.Equal("NeedsReview", dto.BusinessStatus);
        Assert.Equal("Email", dto.SourceSystem);
        Assert.Equal("reviewer-1", dto.AssignedTo);
        Assert.True(dto.RequiresReview);
        Assert.True(dto.ExtractionConfidence > 0);
        Assert.Equal("InReview", dto.ReviewStatus);
    }

    [Fact]
    public void ToReviewWorkspaceDto_Should_Combine_All_Sections()
    {
        var document = new DocumentContext(Guid.NewGuid(), "sample.pdf", "application/pdf", 12, "Upload", "Invoice", "user-4", "sample.pdf", 1, ProcessingStage.ExtractionCompleted)
        {
            DocumentType = "Invoice",
            Status = DocumentStatus.Processing,
            Progress = 85,
            ContentBytes = "Invoice Number: INV-1"u8.ToArray(),
            ExtractionResult = new ExtractionResult(
                Guid.NewGuid(),
                ExtractionEngineNames.SyncfusionSmartDataExtraction,
                new Dictionary<string, string>
                {
                    ["Invoice Number"] = "INV-1"
                },
                new[] { new ExtractedField { Name = "Invoice Number", Value = "INV-1", Confidence = 0.91m, PageNumber = 1, Source = "OCR" } }),
            ClassificationResult = new ClassificationResult(
                Guid.NewGuid(),
                "Invoice",
                95m,
                "Bold-IDP-Classifier",
                "1.0",
                "Completed",
                new[] { "Invoice" })
        };

        var accessContext = new ReviewWorkspaceAccessContext(
            "reviewer-2",
            document.TenantId,
            true,
            true,
            true,
            true,
            true,
            true);

        var dto = DocumentMappingProfile.ToReviewWorkspaceDto(document, null, accessContext);

        Assert.Equal(document.Id, dto.Document.DocumentId);
        Assert.Equal("Invoice", dto.Document.DocumentType);
        Assert.NotNull(dto.Lifecycle);
        Assert.NotNull(dto.Classification);
        Assert.NotNull(dto.Extraction);
        Assert.NotNull(dto.Viewer);
        Assert.NotNull(dto.Review);
        Assert.NotNull(dto.Permissions);
        Assert.True(dto.Permissions.CanDownload);
        Assert.True(dto.Viewer.CanDownload);
        Assert.True(dto.Viewer.DocumentAvailable);
        Assert.EndsWith("/file", dto.Viewer.ViewerUrl);
        Assert.True(dto.Extraction.FieldCount > 0);
        Assert.Equal("Invoice", dto.Classification.DocumentType);
    }
}
