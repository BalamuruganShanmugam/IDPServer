using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using BoldIdp.SharedKernel;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ExtractionPersistenceTests
{
    [Fact]
    public async Task SaveExtractionAsync_Should_Persist_And_Sync_Document_Snapshot()
    {
        var documentRepository = new InMemoryDocumentRepository();
        var extractionRepository = new InMemoryDocumentExtractionRepository(documentRepository);
        var service = new ExtractionStorageService(extractionRepository, documentRepository);

        var document = new DocumentContext(Guid.NewGuid(), "NewInvoice.pdf", "application/pdf", 2048, "Portal", "Invoice", "tester", "NewInvoice.pdf", 1, ProcessingStage.ExtractionProcessing)
        {
            Status = DocumentStatus.Processing,
            Progress = 75
        };

        await documentRepository.UpsertAsync(document);

        var extraction = new DocumentExtraction(
            document.Id,
            "Invoice",
            ExtractionEngineNames.SyncfusionSmartDataExtraction,
            ExtractionEngineNames.SyncfusionSmartDataExtractionVersion,
            97.1m,
            DateTimeOffset.Parse("2026-10-15T12:30:00Z"),
            [
                new DocumentExtractionField
                {
                    FieldName = "Invoice Number",
                    FieldValue = "INV-2026-2001",
                    Confidence = 98.8m,
                    PageNumber = 1,
                    Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource,
                    ValidationStatus = "Validated",
                    LocationMetadata = "{\"polygon\":[{\"x\":10,\"y\":20},{\"x\":30,\"y\":40}]}",
                    ConfidenceSource = "Syncfusion"
                }
            ],
            "{\"native\":true}",
            "{\"native\":true}");

        var saved = await service.SaveExtractionAsync(extraction);
        var stored = await extractionRepository.GetByDocumentIdAsync(document.Id);
        var reloaded = await documentRepository.GetByIdAsync(document.Id);

        Assert.NotNull(saved);
        Assert.NotNull(stored);
        Assert.NotNull(reloaded);
        Assert.Equal(document.Id, stored!.DocumentId);
        Assert.Single(stored.Fields);
        Assert.NotNull(reloaded!.ExtractionResult);
        Assert.Equal(ExtractionEngineNames.SyncfusionSmartDataExtraction, reloaded.ExtractionResult!.ProviderName);
        Assert.Equal(97.1m, reloaded.ExtractionResult.OverallConfidence);
        Assert.Equal("Invoice Number", reloaded.ExtractionResult.DetailedFields.Single().Name);
        Assert.Contains(reloaded.AuditTrail, entry => entry.Action == "ExtractionPersisted");
    }

    [Fact]
    public async Task GetHighlightsAsync_Should_Return_Persisted_Metadata()
    {
        var documentRepository = new InMemoryDocumentRepository();
        var extractionRepository = new InMemoryDocumentExtractionRepository(documentRepository);
        var service = new ExtractionStorageService(extractionRepository, documentRepository);

        var document = new DocumentContext(Guid.NewGuid(), "Invoice.pdf", "application/pdf", 4096, "Portal", "Invoice", "tester", "Invoice.pdf", 1, ProcessingStage.ExtractionCompleted)
        {
            Status = DocumentStatus.Processing,
            Progress = 85,
            ExtractionResult = new ExtractionResult(
                Guid.NewGuid(),
                "Syncfusion Smart Data Extraction",
                new Dictionary<string, string>
                {
                    ["Invoice Number"] = "INV-2026-2001"
                },
                [
                    new ExtractedField
                    {
                        Name = "Invoice Number",
                        Value = "INV-2026-2001",
                        Confidence = 0.98m,
                        PageNumber = 1,
                        Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource,
                        LocationMetadata = "{\"polygon\":[{\"x\":10,\"y\":20},{\"x\":30,\"y\":40}]}"
                    }
                ],
                "{\"native\":true}")
            {
                OverallConfidence = 97.1m,
                ProcessedAtUtc = DateTimeOffset.Parse("2026-10-15T12:30:00Z")
            }
        };

        await documentRepository.UpsertAsync(document);
        await service.SaveExtractionAsync(ExtractionPersistenceMapper.ToDocumentExtraction(document));

        var highlights = await service.GetHighlightsAsync(document.Id);

        Assert.NotEmpty(highlights);
        var highlight = highlights.First();
        Assert.False(string.IsNullOrWhiteSpace(highlight.LocationMetadata));
        Assert.Equal("Invoice", highlight.DocumentType);
    }
}