using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// A schema change sends documents under review straight back to processing (never "Rejected"), and saving the schema is never
/// blocked by what uses a field: business rules and mappings follow the change.
/// </summary>
public sealed class SchemaChangeReprocessTests
{
    private sealed class Documents : BoldIdp.Domain.IDocumentRepository
    {
        public readonly Dictionary<Guid, DocumentContext> Items = new();
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(Items.Values.ToList());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { Items[document.Id] = document; return Task.CompletedTask; }
    }

    private sealed class NoSignature : IAuditIntegrityService
    {
        public ReviewAudit Sign(ReviewAudit entry) => entry;
        public bool Verify(ReviewAudit entry) => true;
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

    private static Review NewReview(DocumentContext document) =>
        Review.Create(document.TenantId, document.Id, Guid.NewGuid(), "invoice.pdf", "Invoice", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);

    [Fact]
    public void A_schema_change_supersedes_the_review_instead_of_rejecting_it()
    {
        var review = NewReview(new DocumentContext { Id = Guid.NewGuid(), TenantId = Guid.NewGuid() });
        review.ClearDomainEvents();
        review.CloseForSchemaChange("The Invoice schema changed.", DateTime.UtcNow);

        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.Superseded, review.ReviewStatus);
        Assert.True(review.IsTerminal);
        Assert.Null(review.RejectionReason);
        var e = Assert.IsType<ReviewSuperseded>(Assert.Single(review.DomainEvents));
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview, e.StatusBefore);
    }

    [Fact]
    public async Task The_document_goes_from_review_straight_to_processing_and_a_processing_job_is_queued()
    {
        var documents = new Documents();
        var document = new DocumentContext { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Status = DocumentStatus.ReviewRequired, SchemaName = "Invoice" };
        await documents.UpsertAsync(document);
        var review = NewReview(document);
        review.ClearDomainEvents();
        var audit = new InMemoryReviewAuditRepository();
        var publisher = new InMemoryReviewEventPublisher();
        var drain = new ReviewEventDrain(audit, publisher, new NoSignature(), documents: documents);

        review.CloseForSchemaChange("The Invoice schema changed.", DateTime.UtcNow);
        await drain.DrainAsync(review, "corr-1");

        var stored = documents.Items[document.Id];
        Assert.Equal(DocumentStatus.Processing, stored.Status);
        Assert.Equal(ProcessingStage.ReprocessRequired, stored.CurrentStage);
        Assert.Contains(stored.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.ReprocessRequested, StringComparison.Ordinal));
        Assert.DoesNotContain(stored.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.ReviewRejected, StringComparison.Ordinal));
        var entries = await audit.GetAuditHistoryAsync(review.TenantId, review.Id);
        Assert.Equal([nameof(ReviewSuperseded)], entries.Select(x => x.EventType));
        Assert.Equal("Review Replaced (Schema Changed)", HistoryEventTypes.Catalogue[HistoryEventTypes.ReviewSuperseded].Label);

        Assert.True(publisher.Reader.TryRead(out var published));
        var reviews = new InMemoryReviewRepository();
        await reviews.SaveAsync(review);
        var jobs = new Jobs();
        var queue = new Queue();
        await new ReviewEventProcessor(reviews, jobs, queue, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReviewEventProcessor>.Instance).ProcessAsync(published!, default);
        Assert.Equal(document.Id, Assert.Single(jobs.Saved).DocumentId);
        Assert.Equal(jobs.Saved[0].JobId, Assert.Single(queue.Queued));
    }

    // ---- nothing blocks a schema save --------------------------------------------------------------------------

    private static SchemaRuleDefinition Rule(string id, string expression) => new(id, SchemaRuleType.CustomExpression, SchemaRuleSeverity.Error, expression, "Check it");

    [Fact]
    public void Business_rules_follow_a_rename_and_a_rule_using_a_removed_field_is_removed()
    {
        var rules = new[] { Rule("total", "Total > 0 && Vendor != 'Vendor'"), Rule("tax", "Tax <= Total"), Rule("date", "isEmpty(DueDate) || DueDate >= InvoiceDate") };
        var (result, notes) = PackageFieldReferences.ReconcileRules(rules,
            [new SchemaFieldChange(SchemaFieldChangeKind.Renamed, "Vendor", "Supplier"), new SchemaFieldChange(SchemaFieldChangeKind.Removed, "Tax")]);

        // Quoted text is not a field name.
        Assert.Equal(["Total > 0 && Supplier != 'Vendor'", "isEmpty(DueDate) || DueDate >= InvoiceDate"], result.Select(r => r.Expression));
        Assert.Contains("Rule 'tax' is removed: it uses Tax.", notes);
        Assert.Same(rules, PackageFieldReferences.ReconcileRules(rules, [new SchemaFieldChange(SchemaFieldChangeKind.Renamed, "Other", "Other2")]).Rules);
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private static FieldDefinition Leaf(string name, FieldDataType type = FieldDataType.String) => new(name, type, false, null, 1);

    [Fact]
    public async Task Removing_a_field_used_by_a_rule_and_by_every_mapping_entry_saves()
    {
        var repo = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var created = await new CreateBlankPackageCommandHandler(repo, TimeProvider.System, new GuidPackageIdGenerator())
            .Handle(new CreateBlankPackageCommand(new CreateBlankPackageRequest("Statements", null, "Statement", "Finance", null), true), default);
        var id = created.Package!.Summary.Id;
        var handler = new SaveArtifactCommandHandler(repo, TimeProvider.System);
        var first = await handler.Handle(new SaveArtifactCommand(id, created.Package.Summary.PackageVersion,
            new SchemaArtifactChange(new SchemaDefinition("Statements", "Statement", [Leaf("Number"), Leaf("Total", FieldDataType.Number)], [Rule("positive", "Total > 0")])), true, true), default);
        Assert.Equal(SchemaPackageOutcome.Success, first.Outcome);
        var mapped = await handler.Handle(new SaveArtifactCommand(id, first.Package!.Summary.PackageVersion,
            new MappingArtifactChange([new MappingDefinition(MappingDestination.Custom, [new MappingEntryDefinition("Total", "total")])]), true), default);
        Assert.Equal(SchemaPackageOutcome.Success, mapped.Outcome);

        // The client sends the rule unchanged: the server removes it with the field.
        var saved = await handler.Handle(new SaveArtifactCommand(id, mapped.Package!.Summary.PackageVersion,
            new SchemaArtifactChange(new SchemaDefinition("Statements", "Statement", [Leaf("Number")], [Rule("positive", "Total > 0")])), true, true), default);

        Assert.Equal(SchemaPackageOutcome.Success, saved.Outcome);
        var stored = (await repo.GetAsync(new PackageId(id)))!.Package;
        Assert.Empty(stored.Schema.Rules);
        Assert.Empty(stored.Mappings);
    }
}
