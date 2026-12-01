using BoldIdp.Domain.Documents;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class InMemoryDocumentRepositoryTests
{
    [Fact]
    public async Task SaveAsync_Should_Persist_Document()
    {
        var repository = new InMemoryDocumentRepository();
        var document = CreateDocument();

        await repository.SaveAsync(document);

        var saved = await repository.GetAsync(document.Id);
        Assert.Same(document, saved);
    }

    [Fact]
    public async Task GetAsync_Should_Return_Null_For_Missing_Document()
    {
        var repository = new InMemoryDocumentRepository();

        var document = await repository.GetAsync(Guid.NewGuid());

        Assert.Null(document);
    }

    [Fact]
    public async Task GetAllAsync_Should_Return_All_Documents()
    {
        var repository = new InMemoryDocumentRepository();
        var first = CreateDocument();
        var second = CreateDocument();

        await repository.SaveAsync(first);
        await repository.SaveAsync(second);

        var documents = await repository.GetAllAsync();

        Assert.Equal(2, documents.Count);
        Assert.Contains(first, documents);
        Assert.Contains(second, documents);
    }

    [Fact]
    public async Task UpdateAsync_Should_Persist_Updated_Document()
    {
        var repository = new InMemoryDocumentRepository();
        var document = CreateDocument();

        await repository.SaveAsync(document);

        document.Status = "Processing";
        document.CurrentStage = "OCRProcessing";
        document.Progress = 25;

        await repository.UpdateAsync(document);

        var updated = await repository.GetAsync(document.Id);
        Assert.NotNull(updated);
        Assert.Equal("Processing", updated!.Status);
        Assert.Equal("OCRProcessing", updated.CurrentStage);
        Assert.Equal(25, updated.Progress);
    }

    [Fact]
    public async Task ExistsAsync_Should_Return_True_When_Document_Exists()
    {
        var repository = new InMemoryDocumentRepository();
        var document = CreateDocument();

        await repository.SaveAsync(document);

        var exists = await repository.ExistsAsync(document.Id);

        Assert.True(exists);
    }

    [Fact]
    public async Task ExistsAsync_Should_Return_False_For_Missing_Document()
    {
        var repository = new InMemoryDocumentRepository();

        var exists = await repository.ExistsAsync(Guid.NewGuid());

        Assert.False(exists);
    }

    private static Document CreateDocument()
    {
        return new Document
        {
            Id = Guid.NewGuid(),
            FileName = "InsuranceClaim.pdf",
            StoragePath = "storage/documents/2026/10/InsuranceClaim.pdf",
            ContentType = "application/pdf",
            FileSize = 1024,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }
}
