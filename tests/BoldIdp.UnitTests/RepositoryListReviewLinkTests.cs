using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests;

/// <summary>The repository list must report each document's review the same way the details endpoint does.</summary>
public sealed class RepositoryListReviewLinkTests
{
    private static DocumentContext Doc(Guid tenant, string name, DocumentStatus status) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant,
        FileName = name,
        DisplayFileName = name,
        Status = status,
        CurrentStage = ProcessingStage.ExtractionCompleted,
        CreatedAt = DateTime.UtcNow,
        UploadedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    private static Review ReviewFor(DocumentContext d)
    {
        var template = NewReview();
        return Review.Create(d.TenantId, d.Id, Guid.NewGuid(), d.FileName, "Invoice", template.Reasons, template.OriginalFields, DateTime.UtcNow);
    }

    private sealed class Docs(params DocumentContext[] documents) : IDocumentRepository
    {
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(documents.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(documents);
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task Repository_List_Sets_HasReview_And_ReviewId_Only_For_Documents_That_Have_One()
    {
        var tenant = Guid.NewGuid();
        var needsReview = Doc(tenant, "claim.pdf", DocumentStatus.ReviewRequired);
        var ready = Doc(tenant, "invoice.pdf", DocumentStatus.Ready);
        var otherTenantDoc = Doc(Guid.NewGuid(), "other.pdf", DocumentStatus.ReviewRequired);
        var reviews = new InMemoryReviewRepository();
        var review = ReviewFor(needsReview);
        await reviews.SaveAsync(review);
        await reviews.SaveAsync(ReviewFor(otherTenantDoc));

        var handler = new GetDocumentRepositoryQueryHandler(new Docs(needsReview, ready), reviews);
        var items = (await handler.Handle(new GetDocumentRepositoryQuery(tenant), default)).Data!.Items;

        var linked = items.Single(i => i.DocumentId == needsReview.Id);
        Assert.True(linked.HasReview);
        Assert.Equal(review.Id, linked.ReviewId);
        var unlinked = items.Single(i => i.DocumentId == ready.Id);
        Assert.False(unlinked.HasReview);
        Assert.Null(unlinked.ReviewId);
        Assert.Equal("NeedsReview", linked.ReviewStatus);
        Assert.Null(unlinked.ReviewStatus);
    }

    [Fact]
    public async Task Repository_List_Shows_InReview_While_A_Lock_Is_Held_And_NeedsReview_After_Release()
    {
        var tenant = Guid.NewGuid();
        var doc = Doc(tenant, "claim.pdf", DocumentStatus.ReviewRequired);
        var reviews = new InMemoryReviewRepository();
        var review = ReviewFor(doc);
        var user = Guid.NewGuid();
        review.AcquireLock(user, TimeSpan.FromSeconds(90), DateTime.UtcNow);
        await reviews.SaveAsync(review);
        var handler = new GetDocumentRepositoryQueryHandler(new Docs(doc), reviews);

        Assert.Equal("InReview", Assert.Single((await handler.Handle(new GetDocumentRepositoryQuery(tenant), default)).Data!.Items).ReviewStatus);

        review.ReleaseLock(user, false, DateTime.UtcNow);
        await reviews.UpdateAsync(review);

        Assert.Equal("NeedsReview", Assert.Single((await handler.Handle(new GetDocumentRepositoryQuery(tenant), default)).Data!.Items).ReviewStatus);
    }

    [Fact]
    public async Task Recent_List_Sets_HasReview_And_ReviewId()
    {
        var tenant = Guid.NewGuid();
        var doc = Doc(tenant, "claim.pdf", DocumentStatus.ReviewRequired);
        var reviews = new InMemoryReviewRepository();
        var review = ReviewFor(doc);
        await reviews.SaveAsync(review);

        var handler = new GetRecentDocumentsQueryHandler(new Docs(doc), reviews);
        var item = Assert.Single((await handler.Handle(new GetRecentDocumentsQuery(tenant, 5), default)).Data!.Items);

        Assert.True(item.HasReview);
        Assert.Equal(review.Id, item.ReviewId);
    }
}
