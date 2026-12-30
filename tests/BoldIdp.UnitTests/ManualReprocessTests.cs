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
        public readonly ReviewLockService Locks;
        public readonly ReviewEventDrain Drain;

        public Rig()
        {
            Drain = new ReviewEventDrain(new InMemoryReviewAuditRepository(), Publisher, new NoSignature(), documents: Documents);
            Locks = new ReviewLockService(new ReviewTenantGuard(Reviews, new AnyReviewer()), Reviews, new ReviewLockOptions(), Drain);
            Service = new DocumentReprocessService(Documents, Reviews, Locks, Drain, Jobs, Uploads);
        }

        public async Task<DocumentContext> AddAsync(DocumentStatus status, Guid? tenant = null)
        {
            var document = new DocumentContext { Id = Guid.NewGuid(), TenantId = tenant ?? Tenant, Status = status, SchemaName = "Invoice", DocumentType = "Unknown" };
            await Documents.UpsertAsync(document);
            return document;
        }

        public async Task<Review> AddReviewAsync(DocumentContext document)
        {
            var review = Review.Create(document.TenantId, document.Id, Guid.NewGuid(), "a.pdf", "Unknown", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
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
    public async Task A_document_another_person_is_reviewing_is_skipped_and_its_review_is_kept()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var review = await rig.AddReviewAsync(document);
        var reviewer = Guid.NewGuid();
        await rig.Locks.AcquireAsync(Tenant, review.Id, reviewer, false, default);

        var other = await rig.Service.RequestAsync(Tenant, [document.Id], reextract: false, "bob", default, Guid.NewGuid().ToString());

        Assert.Empty(other.Queued);
        Assert.Equal(DocumentReprocessService.InReviewByAnotherReason, Assert.Single(other.Skipped).Reason);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.InReview, (await rig.Reviews.GetAsync(Tenant, review.Id))!.ReviewStatus);

        var own = await rig.Service.RequestAsync(Tenant, [document.Id], reextract: false, "alice", default, reviewer.ToString());
        Assert.Equal([document.Id], own.Queued);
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
    public async Task A_document_whose_processing_failed_is_queued_directly_and_a_rejected_one_is_not_reprocessed()
    {
        var rig = new Rig();
        var failed = await rig.AddAsync(DocumentStatus.Failed);
        var rejected = await rig.AddAsync(DocumentStatus.Rejected);

        var result = await rig.Service.RequestAsync(Tenant, [failed.Id, rejected.Id], reextract: false, "alice", default);

        Assert.Equal([failed.Id], result.Queued);
        Assert.Equal(DocumentReprocessService.RejectedReason, Assert.Single(result.Skipped).Reason);
        Assert.Equal(DocumentStatus.Rejected, rig.Documents.Items[rejected.Id].Status);
        Assert.Single(rig.Uploads.Queued);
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
        Assert.Equal(3, all.Count);
        Assert.DoesNotContain(rejected.Id, all);
        Assert.DoesNotContain(approved.Id, all);
        Assert.DoesNotContain(processing.Id, all);
        Assert.True(ReprocessScopes.IsKnown("NotApproved"));
        Assert.False(ReprocessScopes.IsKnown("everything"));
    }

    private sealed class NoSystemPackages : BoldIdp.Application.SchemaPackages.ISchemaPackageSource
    {
        public IReadOnlyList<BoldIdp.Domain.SchemaPackages.SchemaPackage> GetAll() => [];
        public BoldIdp.Domain.SchemaPackages.SchemaPackage? FindByDocumentType(string documentType) => null;
        public BoldIdp.Domain.SchemaPackages.SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class NoDestinations : BoldIdp.Domain.Integrations.IIntegrationDestinationRepository
    {
        private static Task<IEnumerable<BoldIdp.Domain.Integrations.IntegrationDestination>> None() => Task.FromResult(Enumerable.Empty<BoldIdp.Domain.Integrations.IntegrationDestination>());
        public Task<BoldIdp.Domain.Integrations.IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) => Task.FromResult<BoldIdp.Domain.Integrations.IntegrationDestination?>(null);
        public Task<IEnumerable<BoldIdp.Domain.Integrations.IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default) => None();
        public Task<IEnumerable<BoldIdp.Domain.Integrations.IntegrationDestination>> GetByTypeAsync(Guid tenantId, BoldIdp.Domain.Integrations.IntegrationDestinationType destinationType, CancellationToken ct = default) => None();
        public Task<IEnumerable<BoldIdp.Domain.Integrations.IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default) => None();
        public Task<BoldIdp.Domain.Integrations.IntegrationDestination> CreateAsync(BoldIdp.Domain.Integrations.IntegrationDestination destination, CancellationToken ct = default) => Task.FromResult(destination);
        public Task<BoldIdp.Domain.Integrations.IntegrationDestination> UpdateAsync(BoldIdp.Domain.Integrations.IntegrationDestination destination, CancellationToken ct = default) => Task.FromResult(destination);
        public Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default) => Task.FromResult(false);
    }

    [Fact]
    public async Task A_schema_change_reprocesses_reviews_of_every_tenant_not_only_the_default_one()
    {
        var rig = new Rig();
        var signedInTenant = Guid.Parse("7a1c2f00-0000-0000-0000-00000000abcd");
        var theirs = await rig.AddAsync(DocumentStatus.ReviewRequired, signedInTenant);
        var theirReview = await rig.AddReviewAsync(theirs);
        var defaults = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var defaultReview = await rig.AddReviewAsync(defaults);
        var service = new BoldIdp.Application.SchemaPackages.SchemaChangeService(
            new InMemorySchemaPackageRepository(new NoSystemPackages()), new NoDestinations(), rig.Reviews, rig.Locks, rig.Drain, rig.Documents);
        var change = new BoldIdp.Application.SchemaPackages.SchemaFieldChange(BoldIdp.Application.SchemaPackages.SchemaFieldChangeKind.Renamed, "InvoiceNo", "InvoiceNumber", null, null);

        var outcome = await service.ApplyAsync("Invoice", [change], "1.0", "1.1", default);
        await rig.ConsumeAsync();

        Assert.Equal(2, outcome.DocumentsReprocessing);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.Superseded, (await rig.Reviews.GetAsync(signedInTenant, theirReview.Id))!.ReviewStatus);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.Superseded, (await rig.Reviews.GetAsync(Tenant, defaultReview.Id))!.ReviewStatus);
        Assert.Equal(DocumentStatus.Processing, rig.Documents.Items[theirs.Id].Status);
        // Listed as reprocessing until the re-match finishes.
        Assert.Contains(await service.ReprocessingAsync("Invoice", default), d => d.DocumentId == theirs.Id && d.Reason == Review.SchemaChangedReason);
        Assert.Equal(2, rig.Rematch.Queued.Count);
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
