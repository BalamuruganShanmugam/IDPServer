using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ReviewWorkspaceLifecycleTests
{
    [Fact]
    public async Task BuildAsync_Should_Block_When_Document_Is_Not_ReviewRequired()
    {
        var documentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var document = CreateDocument(documentId, tenantId, DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, 75);

        var service = new ReviewWorkspaceService(
            new TestDocumentRepository(document),
            new TestExtractionRepository(),
            NullLogger<ReviewWorkspaceService>.Instance);

        var result = await service.BuildAsync(new GetDocumentReviewWorkspaceQuery(documentId, ViewerId: "viewer", TenantId: tenantId, CanView: true, CanDownload: true), CancellationToken.None);

        Assert.True(result.Found);
        Assert.True(result.Forbidden);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task BuildAsync_Should_Return_Workspace_When_Document_Is_ReviewRequired()
    {
        var documentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var document = CreateDocument(documentId, tenantId, DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted, 100);
        var extraction = new DocumentExtraction(documentId, "Invoice", "TestExtraction", "1.0", 0.95m, DateTimeOffset.Parse("2026-10-19T12:20:00Z"));

        var service = new ReviewWorkspaceService(
            new TestDocumentRepository(document),
            new TestExtractionRepository(extraction),
            NullLogger<ReviewWorkspaceService>.Instance);

        var result = await service.BuildAsync(new GetDocumentReviewWorkspaceQuery(documentId, ViewerId: "viewer", TenantId: tenantId, CanView: true, CanDownload: true, CanReview: true), CancellationToken.None);

        Assert.True(result.Found);
        Assert.False(result.Forbidden);
        Assert.False(result.Conflict);
        Assert.NotNull(result.Data);
        Assert.Equal("ReviewRequired", result.Data!.Lifecycle.DocumentStatus);
        Assert.Equal("ExtractionCompleted", result.Data.Lifecycle.CurrentStage);
        Assert.Equal(100, result.Data.Lifecycle.Progress);
    }

    [Fact]
    public async Task BuildAsync_Should_Block_When_Document_Is_Failed()
    {
        var documentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var document = CreateDocument(documentId, tenantId, DocumentStatus.Failed, ProcessingStage.Failed, 0);

        var service = new ReviewWorkspaceService(
            new TestDocumentRepository(document),
            new TestExtractionRepository(),
            NullLogger<ReviewWorkspaceService>.Instance);

        var result = await service.BuildAsync(new GetDocumentReviewWorkspaceQuery(documentId, ViewerId: "viewer", TenantId: tenantId, CanView: true, CanDownload: true), CancellationToken.None);

        Assert.True(result.Found);
        Assert.True(result.Forbidden);
        Assert.Null(result.Data);
    }

    private static DocumentContext CreateDocument(Guid documentId, Guid tenantId, DocumentStatus status, ProcessingStage stage, int progress)
    {
        return new DocumentContext
        {
            Id = documentId,
            TenantId = tenantId,
            OriginalFileName = "invoice.pdf",
            FileName = "invoice.pdf",
            DisplayFileName = "invoice.pdf",
            ContentType = "application/pdf",
            ContentLength = 128,
            StoragePath = "storage/documents/invoice.pdf",
            ContentBytes = "Invoice Number: INV-001"u8.ToArray(),
            CreatedBy = "tester",
            CreatedAt = DateTime.UtcNow,
            UploadedAtUtc = DateTimeOffset.Parse("2026-10-19T11:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T12:00:00Z"),
            Status = status,
            CurrentStage = stage,
            Progress = progress,
            ExtractionResult = new ExtractionResult(documentId, "TestExtraction", new Dictionary<string, string> { ["InvoiceNumber"] = "INV-001" }, Array.Empty<ExtractedField>(), "{}")
            {
                OverallConfidence = 0.95m
            }
        };
    }

    private sealed class TestDocumentRepository : IDocumentRepository
    {
        private readonly Dictionary<Guid, DocumentContext> _documents = new();

        public TestDocumentRepository(params DocumentContext[] documents)
        {
            foreach (var document in documents)
            {
                _documents[document.Id] = document;
            }
        }

        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            _documents.TryGetValue(id, out var document);
            return Task.FromResult(document);
        }

        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<DocumentContext> documents = _documents.Values.ToArray();
            return Task.FromResult(documents);
        }

        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            _documents[document.Id] = document;
            return Task.CompletedTask;
        }
    }

    private sealed class TestExtractionRepository : IDocumentExtractionRepository
    {
        private readonly Dictionary<Guid, DocumentExtraction> _extractions = new();

        public TestExtractionRepository(params DocumentExtraction[] extractions)
        {
            foreach (var extraction in extractions)
            {
                _extractions[extraction.DocumentId] = extraction;
            }
        }

        public Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
        {
            _extractions[extraction.DocumentId] = extraction;
            return Task.FromResult(extraction);
        }

        public Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
        {
            _extractions[extraction.DocumentId] = extraction;
            return Task.FromResult<DocumentExtraction?>(extraction);
        }

        public Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            _extractions.TryGetValue(documentId, out var extraction);
            return Task.FromResult(extraction);
        }

        public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default)
        {
            var extraction = _extractions.Values.FirstOrDefault(item => item.Id == extractionId);
            return Task.FromResult(extraction);
        }

        public Task<DocumentExtractionField?> GetFieldAsync(Guid extractionId, Guid fieldId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<DocumentExtractionField?>(null);
        }

        public Task<DocumentExtractionField?> UpdateValidationStatusAsync(Guid extractionId, Guid fieldId, string validationStatus, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<DocumentExtractionField?>(null);
        }

        public Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<FieldHighlight> highlights = Array.Empty<FieldHighlight>();
            return Task.FromResult(highlights);
        }
    }
}
