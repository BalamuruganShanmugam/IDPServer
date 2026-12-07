using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Processing;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Manual reprocess: documents in review, failed or rejected are sent back for processing (classified again against the current
/// schemas, from the saved extraction by default); approved, archived and processing documents are skipped with a reason.
/// </summary>
public sealed class ManualReprocessTests
{
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private sealed class Documents : BoldIdp.Domain.IDocumentRepository
    {
        public readonly Dictionary<Guid, DocumentContext> Items = new();
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(Items.Values.ToList());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { Items[document.Id] = document; return Task.CompletedTask; }
    }

    private sealed class Jobs : IProcessingJobRepository
    {
        public readonly List<DocumentProcessingJob> Saved = [];
        public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) { Saved.Add(job); return Task.CompletedTask; }
        public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult(Saved.FirstOrDefault(j => j.JobId == jobId));
        public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentProcessingJob>>(Saved);
        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentProcessingJob>>(Saved);
    }

    private sealed class Queue : IBackgroundJobQueue
    {
        public readonly List<Guid> Queued = [];
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { Queued.Add(jobId); return Task.CompletedTask; }
        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) => Task.FromResult(Guid.Empty);
    }

    private sealed class RematchQueue : IRematchQueue
    {
        public readonly List<Guid> Queued = [];
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { Queued.Add(jobId); return Task.CompletedTask; }
        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) => Task.FromResult(Guid.Empty);
    }

    private sealed class NoSignature : IAuditIntegrityService
    {
        public ReviewAudit Sign(ReviewAudit entry) => entry;
        public bool Verify(ReviewAudit entry) => true;
    }

    private sealed class AnyReviewer : IReviewerRoleLookup
    {
        public Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class Rig
    {
        public readonly Documents Documents = new();
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly InMemoryReviewEventPublisher Publisher = new();
        public readonly Jobs Jobs = new();
        public readonly Queue Uploads = new();
        public readonly RematchQueue Rematch = new();
        public readonly DocumentReprocessService Service;

        public Rig()
        {
            var drain = new ReviewEventDrain(new InMemoryReviewAuditRepository(), Publisher, new NoSignature(), documents: Documents);
            var locks = new ReviewLockService(new ReviewTenantGuard(Reviews, new AnyReviewer()), Reviews, new ReviewLockOptions(), drain);
            Service = new DocumentReprocessService(Documents, Reviews, locks, drain, Jobs, Uploads);
        }

        public async Task<DocumentContext> AddAsync(DocumentStatus status)
        {
            var document = new DocumentContext { Id = Guid.NewGuid(), TenantId = Tenant, Status = status, SchemaName = "Invoice", DocumentType = "Unknown" };
            await Documents.UpsertAsync(document);
            return document;
        }

        public async Task<Review> AddReviewAsync(DocumentContext document)
        {
            var review = Review.Create(Tenant, document.Id, Guid.NewGuid(), "a.pdf", "Unknown", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
            review.ClearDomainEvents();
            await Reviews.SaveAsync(review);
            return review;
        }

        /// <summary>Runs the review consumer on what the drain published, as the hosted consumer would.</summary>
        public async Task ConsumeAsync()
        {
            var consumer = new ReviewEventProcessor(Reviews, Jobs, Uploads, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReviewEventProcessor>.Instance, rematch: Rematch);
            while (Publisher.Reader.TryRead(out var e)) await consumer.ProcessAsync(e, default);
        }
    }

    [Fact]
    public async Task A_document_in_review_gets_its_review_replaced_and_is_classified_again_on_the_upload_queue()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var review = await rig.AddReviewAsync(document);

        var result = await rig.Service.RequestAsync(Tenant, [document.Id], reextract: false, "alice", default);
        await rig.ConsumeAsync();

        Assert.Equal([document.Id], result.Queued);
        var closed = (await rig.Reviews.GetAsync(Tenant, review.Id))!;
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.Superseded, closed.ReviewStatus);
        Assert.Null(closed.RejectionReason);
        Assert.Equal(DocumentStatus.Processing, rig.Documents.Items[document.Id].Status);
        var job = Assert.Single(rig.Jobs.Saved);
        Assert.Equal(ManualReprocess.ReclassifyStage, job.CurrentStage);
        Assert.Equal([job.JobId], rig.Uploads.Queued);
        Assert.Empty(rig.Rematch.Queued);
    }

    [Fact]
    public async Task Re_extract_runs_the_full_pipeline()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.ReviewRequired);
        await rig.AddReviewAsync(document);

        await rig.Service.RequestAsync(Tenant, [document.Id], reextract: true, "alice", default);
        await rig.ConsumeAsync();

        Assert.Equal("Queued", Assert.Single(rig.Jobs.Saved).CurrentStage);
        Assert.Single(rig.Uploads.Queued);
    }

    [Fact]
    public async Task Failed_and_rejected_documents_are_queued_directly()
    {
        var rig = new Rig();
        var failed = await rig.AddAsync(DocumentStatus.Failed);
        var rejected = await rig.AddAsync(DocumentStatus.Rejected);

        var result = await rig.Service.RequestAsync(Tenant, [failed.Id, rejected.Id], reextract: false, "alice", default);

        Assert.Equal([failed.Id, rejected.Id], result.Queued);
        Assert.Equal(2, rig.Uploads.Queued.Count);
        Assert.All(rig.Jobs.Saved, j => Assert.Equal(ManualReprocess.ReclassifyStage, j.CurrentStage));
        var doc = rig.Documents.Items[failed.Id];
        Assert.Equal(DocumentStatus.Processing, doc.Status);
        Assert.Equal(ProcessingStage.ReprocessRequired, doc.CurrentStage);
        Assert.Contains(doc.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.ReprocessRequested, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Approved_archived_processing_and_unknown_documents_are_skipped_with_a_reason()
    {
        var rig = new Rig();
        var approved = await rig.AddAsync(DocumentStatus.Completed);
        var archived = await rig.AddAsync(DocumentStatus.Archived);
        var processing = await rig.AddAsync(DocumentStatus.Processing);
        var missing = Guid.NewGuid();

        var result = await rig.Service.RequestAsync(Tenant, [approved.Id, archived.Id, processing.Id, missing], reextract: false, "alice", default);

        Assert.Empty(result.Queued);
        Assert.Equal(DocumentReprocessService.ApprovedReason, result.Skipped.Single(s => s.DocumentId == approved.Id).Reason);
        Assert.Equal(DocumentReprocessService.ApprovedReason, result.Skipped.Single(s => s.DocumentId == archived.Id).Reason);
        Assert.Equal(DocumentReprocessService.ProcessingReason, result.Skipped.Single(s => s.DocumentId == processing.Id).Reason);
        Assert.Equal(DocumentReprocessService.NotFoundReason, result.Skipped.Single(s => s.DocumentId == missing).Reason);
        Assert.Empty(rig.Jobs.Saved);
        Assert.Equal(DocumentStatus.Completed, rig.Documents.Items[approved.Id].Status);
    }

    [Fact]
    public async Task Reprocess_groups_pick_unclassified_failed_or_all_not_approved_documents()
    {
        var rig = new Rig();
        var unknown = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var invoice = await rig.AddAsync(DocumentStatus.ReviewRequired);
        invoice.DocumentType = "Invoice";
        var failed = await rig.AddAsync(DocumentStatus.Failed);
        var rejected = await rig.AddAsync(DocumentStatus.Rejected);
        rejected.DocumentType = "Invoice";
        var approved = await rig.AddAsync(DocumentStatus.Completed);
        var processing = await rig.AddAsync(DocumentStatus.Processing);

        Assert.Equal([unknown.Id], await rig.Service.CandidatesAsync(Tenant, ReprocessScopes.Unclassified, default));
        Assert.Equal([failed.Id], await rig.Service.CandidatesAsync(Tenant, ReprocessScopes.Failed, default));
        var all = await rig.Service.CandidatesAsync(Tenant, ReprocessScopes.NotApproved, default);
        Assert.Equal(4, all.Count);
        Assert.DoesNotContain(approved.Id, all);
        Assert.DoesNotContain(processing.Id, all);
        Assert.True(ReprocessScopes.IsKnown("NotApproved"));
        Assert.False(ReprocessScopes.IsKnown("everything"));
    }

    [Fact]
    public async Task A_schema_change_still_goes_to_the_rematch_queue()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var review = await rig.AddReviewAsync(document);
        review.CloseForSchemaChange("changed", DateTime.UtcNow);
        await rig.Reviews.UpdateAsync(review);
        await new ReviewEventDrain(new InMemoryReviewAuditRepository(), rig.Publisher, new NoSignature(), documents: rig.Documents).DrainAsync(review, "c");

        await rig.ConsumeAsync();

        Assert.Equal(Rematch.Stage, Assert.Single(rig.Jobs.Saved).CurrentStage);
        Assert.Single(rig.Rematch.Queued);
        Assert.Empty(rig.Uploads.Queued);
    }
}
