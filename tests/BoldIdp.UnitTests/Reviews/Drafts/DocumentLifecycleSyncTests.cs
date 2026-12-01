using BoldIdp.Application.Documents;
using BoldIdp.Application;
using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Drafts;

/// <summary>S-00DS: Document.Status is the canonical lifecycle state; review decisions and reconciliation keep it in sync.</summary>
public sealed class DocumentLifecycleSyncTests
{
    private static DocumentContext Doc(Guid id, DocumentStatus status) => new()
    {
        Id = id,
        TenantId = DefaultTenant.Id,
        Status = status,
        DocumentType = "Invoice",
        ClassificationConfidence = 0.9m,
        SchemaName = "Invoice Processing",
        SchemaVersion = "1.0",
        CurrentStage = ProcessingStage.Queued
    };

    private static ReviewEventDrain Drain(IDocumentRepository documents) =>
        new(new InMemoryReviewAuditRepository(), new InMemoryReviewEventPublisher(), TestIntegrity.Service, documents: documents);

    [Fact]
    public async Task Approved_Review_Moves_Document_To_Completed_Idempotently()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var review = NewReview();
        await docs.UpsertAsync(Doc(review.DocumentId, DocumentStatus.ReviewRequired));
        var drain = Drain(docs);

        await drain.DrainAsync(Approved(review), "c1");
        Assert.Equal(DocumentStatus.Completed, (await docs.GetByIdAsync(review.DocumentId))!.Status);

        var trail = (await docs.GetByIdAsync(review.DocumentId))!.AuditTrail.Count;
        await drain.DrainAsync(review, "c1");
        Assert.Equal(trail, (await docs.GetByIdAsync(review.DocumentId))!.AuditTrail.Count);
    }

    [Fact]
    public async Task Rejected_Review_Moves_Document_To_Rejected()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var review = NewReview();
        await docs.UpsertAsync(Doc(review.DocumentId, DocumentStatus.ReviewRequired));
        review.Start(UserA, Now);
        review.AcquireLock(UserA, TimeSpan.FromMinutes(5), Now);
        review.Reject(UserA, "bad scan", false, "n", Now, true);
        await Drain(docs).DrainAsync(review, "c2");

        Assert.Equal(DocumentStatus.Rejected, (await docs.GetByIdAsync(review.DocumentId))!.Status);
    }

    [Fact]
    public async Task Backfill_Reconciles_Stale_Status_And_Is_Idempotent()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var reviews = new InMemoryReviewRepository();
        var review = NewReview();
        var stale = Doc(review.DocumentId, DocumentStatus.Processing);
        await docs.UpsertAsync(stale);
        await reviews.SaveAsync(Review.Create(DefaultTenant.Id, review.DocumentId, Guid.NewGuid(), "d", "Invoice",
            review.Reasons, review.GetEffectiveFields(), DateTime.UtcNow));

        var service = new ReviewBackfillService(docs, new NoopRecords(), reviews, NullLogger<ReviewBackfillService>.Instance);
        await service.RunAsync();
        Assert.Equal(DocumentStatus.ReviewRequired, (await docs.GetByIdAsync(review.DocumentId))!.Status);

        var trail = (await docs.GetByIdAsync(review.DocumentId))!.AuditTrail.Count;
        await service.RunAsync();
        Assert.Equal(trail, (await docs.GetByIdAsync(review.DocumentId))!.AuditTrail.Count);
    }

    [Fact]
    public void Business_Status_Derives_From_Document_Status_Only()
    {
        var doc = Doc(Guid.NewGuid(), DocumentStatus.Processing);
        doc.CurrentStage = ProcessingStage.InReview;
        Assert.Equal("Processing", BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToInboxItemDto(doc).BusinessStatus);
        doc.Status = DocumentStatus.ReviewRequired;
        Assert.Equal("NeedsReview", BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToInboxItemDto(doc).BusinessStatus);
    }

    [Fact]
    public async Task Dashboard_Kpis_And_Filters_Agree_And_Partition_All_Documents()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        foreach (var status in new[] { DocumentStatus.Processing, DocumentStatus.Ready, DocumentStatus.ReviewRequired, DocumentStatus.ReviewRequired, DocumentStatus.Completed, DocumentStatus.Failed })
        {
            var d = Doc(Guid.NewGuid(), status);
            d.CurrentStage = ProcessingStage.InReview; // stage must never influence the status buckets
            await docs.UpsertAsync(d);
        }

        var summary = (await new GetDocumentDashboardSummaryQueryHandler(docs).Handle(new GetDocumentDashboardSummaryQuery(), default)).Data!;
        Assert.Equal(6, summary.Total);
        Assert.Equal(1, summary.Processing);
        Assert.Equal(1, summary.Ready);
        Assert.Equal(2, summary.ReviewRequired);
        Assert.Equal(2, summary.NeedsReview);
        Assert.Equal(1, summary.Completed);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(summary.Total, summary.Processing + summary.Ready + summary.ReviewRequired + summary.Completed + summary.Failed);

        var handler = new GetDocumentsQueryHandler(docs);
        async Task<int> Count(string status) =>
            (await handler.Handle(new GetDocumentsQuery(status), default)).Data!.Count;
        Assert.Equal(summary.Processing, await Count("Processing"));
        Assert.Equal(summary.Ready, await Count("Ready"));
        Assert.Equal(summary.ReviewRequired, await Count("ReviewRequired"));
        Assert.Equal(summary.Completed, await Count("Completed"));
        Assert.Equal(summary.Failed, await Count("Failed"));
    }

    private static Review Approved(Review review)
    {
        review.Start(UserA, Now);
        review.AcquireLock(UserA, TimeSpan.FromMinutes(5), Now);
        review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now);
        return review;
    }

    private sealed class NoopRecords : IReviewRecordService
    {
        public Task<ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReviewRecordOutcome.AlreadyExists);
    }
}
