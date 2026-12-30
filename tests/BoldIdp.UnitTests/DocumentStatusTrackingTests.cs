using BoldIdp.Application.StatusTracking;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Only processing writes the tracked record, so the document itself decides the reported status.</summary>
public sealed class DocumentStatusTrackingTests
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDocumentRepository _tracked = new();
    private readonly InMemoryDocumentRepository _documents = new();

    private async Task<string?> StatusAsync()
    {
        await _tracked.SaveAsync(new BoldIdp.Domain.Documents.Document { Id = _id, Status = "ReviewRequired", CurrentStage = "ExtractionCompleted", Progress = 100 });
        return (await new GetDocumentStatusTrackingQueryHandler(_tracked, _documents).Handle(new GetDocumentStatusTrackingQuery(_id), default))?.Status;
    }

    [Theory]
    [InlineData(DocumentStatus.Completed)]
    [InlineData(DocumentStatus.Rejected)]
    [InlineData(DocumentStatus.ReviewRequired)]
    public async Task The_status_follows_the_document_after_a_review(DocumentStatus status)
    {
        await _documents.UpsertAsync(new DocumentContext { Id = _id, Status = status });
        Assert.Equal(status.ToString(), await StatusAsync());
    }

    [Fact]
    public async Task A_deleted_document_has_no_status() => Assert.Null(await StatusAsync());
}
