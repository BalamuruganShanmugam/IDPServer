using BoldIdp.Application.Documents;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class RepositoryLifecycleTests
{
    [Fact]
    public async Task GetDocumentRepositoryQueryHandler_Should_Use_LastUpdatedUtc_For_Repository_View()
    {
        var firstDocument = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            FileName = "first.pdf",
            DisplayFileName = "first.pdf",
            StoragePath = "storage/first.pdf",
            ContentType = "application/pdf",
            ContentLength = 100,
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.OCRProcessing,
            Progress = 25,
            CreatedAt = DateTime.SpecifyKind(DateTime.Parse("2026-10-19T10:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc),
            UploadedAtUtc = DateTimeOffset.Parse("2026-10-19T10:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T10:05:00Z")
        };

        var secondDocument = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            FileName = "second.pdf",
            DisplayFileName = "second.pdf",
            StoragePath = "storage/second.pdf",
            ContentType = "application/pdf",
            ContentLength = 200,
            Status = DocumentStatus.ReviewRequired,
            CurrentStage = ProcessingStage.ExtractionCompleted,
            Progress = 100,
            CreatedAt = DateTime.SpecifyKind(DateTime.Parse("2026-10-19T11:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc),
            UploadedAtUtc = DateTimeOffset.Parse("2026-10-19T11:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T12:30:00Z")
        };

        var handler = new GetDocumentRepositoryQueryHandler(new TestDocumentRepository(firstDocument, secondDocument), new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewRepository());

        ApiResponse<DocumentRepositoryViewDto> response = await handler.Handle(new GetDocumentRepositoryQuery(), CancellationToken.None);

        Assert.True(response.Succeeded);
        Assert.NotNull(response.Data);
        Assert.Equal(DateTimeOffset.Parse("2026-10-19T12:30:00Z"), response.Data!.LastUpdated);
    }

    [Fact]
    public async Task GetRecentDocumentsQueryHandler_Should_Use_LastUpdatedUtc_For_Recent_View()
    {
        var olderCreatedButNewerUpdated = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            FileName = "recently-updated.pdf",
            DisplayFileName = "recently-updated.pdf",
            StoragePath = "storage/recently-updated.pdf",
            ContentType = "application/pdf",
            ContentLength = 100,
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.ClassificationProcessing,
            Progress = 50,
            CreatedAt = DateTime.SpecifyKind(DateTime.Parse("2026-10-19T12:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc),
            UploadedAtUtc = DateTimeOffset.Parse("2026-10-19T12:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T13:15:00Z")
        };

        var newerCreatedButOlderUpdated = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            FileName = "newer-created.pdf",
            DisplayFileName = "newer-created.pdf",
            StoragePath = "storage/newer-created.pdf",
            ContentType = "application/pdf",
            ContentLength = 100,
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.OCRProcessing,
            Progress = 25,
            CreatedAt = DateTime.SpecifyKind(DateTime.Parse("2026-10-19T13:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc),
            UploadedAtUtc = DateTimeOffset.Parse("2026-10-19T13:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-10-19T13:05:00Z")
        };

        var handler = new GetRecentDocumentsQueryHandler(new TestDocumentRepository(olderCreatedButNewerUpdated, newerCreatedButOlderUpdated), new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewRepository());

        ApiResponse<DocumentRepositoryViewDto> response = await handler.Handle(new GetRecentDocumentsQuery(Limit: 1), CancellationToken.None);

        Assert.True(response.Succeeded);
        Assert.NotNull(response.Data);
        Assert.Single(response.Data!.Items);
        Assert.Equal(DateTimeOffset.Parse("2026-10-19T13:15:00Z"), response.Data.LastUpdated);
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
}
