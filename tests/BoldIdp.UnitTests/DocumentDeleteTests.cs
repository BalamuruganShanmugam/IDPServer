using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Processing;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using StorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;

namespace BoldIdp.UnitTests;

/// <summary>
/// Permanent document delete: the document, its extractions and reviews and its stored file are removed and one admin audit event
/// is written; documents still processing, being reviewed, or of another tenant are skipped with a reason; review audit is untouched.
/// </summary>
public sealed class DocumentDeleteTests
{
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly AdminActor Actor = new(Guid.NewGuid(), "Asha Verma");

    private sealed class Storage : StorageService
    {
        public readonly HashSet<string> Files = [];
        public bool Fail;
        public Task<string> SaveAsync(IFormFile file, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string storagePath, CancellationToken cancellationToken = default) => Task.FromResult(Files.Contains(storagePath));
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new IOException("Storage is unreachable.");
            Files.Remove(storagePath);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig
    {
        public readonly BoldIdp.Infrastructure.InMemoryDocumentRepository Documents = new();
        public readonly BoldIdp.Infrastructure.InMemoryDocumentExtractionRepository Extractions;
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly Storage Files = new();
        public readonly InMemoryAdminAuditEventRepository AuditEvents = new();
        public readonly BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportJobRepository Exports = new();
        public readonly BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportEventRepository ExportEvents = new();
        public readonly BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDocumentRepository Records = new();
        public readonly DocumentDeleteService Service;

        public Rig()
        {
            Extractions = new BoldIdp.Infrastructure.InMemoryDocumentExtractionRepository(Documents);
            var audit = new AdminAuditLog(AuditEvents, new DefaultTenantProvider(), TimeProvider.System, NullLogger<AdminAuditLog>.Instance);
            Service = new DocumentDeleteService(Documents, Extractions, Reviews, Files, audit, exports: Exports, exportEvents: ExportEvents,
                exportLock: new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportExecutionLock(), records: Records);
        }

        public async Task<DocumentContext> AddAsync(DocumentStatus status, Guid? tenant = null)
        {
            var id = Guid.NewGuid();
            var document = new DocumentContext
            {
                Id = id,
                TenantId = tenant ?? Tenant,
                Status = status,
                SchemaName = "Invoice",
                DocumentType = "Invoice",
                DisplayFileName = "invoice.pdf",
                StoragePath = $"documents/{id:N}.pdf"
            };
            await Documents.UpsertAsync(document);
            Files.Files.Add(document.StoragePath);
            await Records.SaveAsync(new BoldIdp.Domain.Documents.Document { Id = id, FileName = "invoice.pdf", StoragePath = document.StoragePath });
            await Extractions.CreateExtractionAsync(new DocumentExtraction { Id = Guid.NewGuid(), DocumentId = id, ExtractedAtUtc = DateTime.UtcNow });
            return document;
        }

        public async Task<Review> AddReviewAsync(DocumentContext document, bool inReview = false)
        {
            var review = Review.Create(document.TenantId, document.Id, Guid.NewGuid(), "invoice.pdf", "Invoice", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
            if (inReview) review.Start(Guid.NewGuid(), DateTime.UtcNow);
            review.ClearDomainEvents();
            await Reviews.SaveAsync(review);
            return review;
        }

        public async Task<IReadOnlyList<AdminAuditEvent>> AuditAsync() =>
            (await AuditEvents.ListAsync(new DefaultTenantProvider().GetTenantId(), null, 1, 50)).Items.ToList();
    }

    [Theory]
    [InlineData(DocumentStatus.Completed)]
    [InlineData(DocumentStatus.ReviewRequired)]
    [InlineData(DocumentStatus.Failed)]
    [InlineData(DocumentStatus.Rejected)]
    [InlineData(DocumentStatus.Ready)]
    [InlineData(DocumentStatus.Archived)]
    public async Task A_finished_document_is_removed_with_its_extraction_reviews_and_file(DocumentStatus status)
    {
        var rig = new Rig();
        var document = await rig.AddAsync(status);
        var review = await rig.AddReviewAsync(document);

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Equal([document.Id], result.Deleted);
        Assert.Empty(result.Skipped);
        Assert.Empty(result.FilesNotRemoved);
        Assert.Null(await rig.Documents.GetByIdAsync(document.Id));
        Assert.False(await rig.Records.ExistsAsync(document.Id));
        Assert.Null(await rig.Extractions.GetByDocumentIdAsync(document.Id));
        Assert.Null(await rig.Reviews.GetAsync(Tenant, review.Id));
        Assert.Empty(rig.Files.Files);
    }

    [Fact]
    public async Task Deleting_a_document_stops_its_waiting_exports_and_keeps_the_others()
    {
        // 0001: the export kept waiting and was sent after the document was deleted.
        var rig = new Rig();
        var (document, other) = (await rig.AddAsync(DocumentStatus.Completed), await rig.AddAsync(DocumentStatus.Completed));
        var now = DateTimeOffset.UtcNow;
        async Task<BoldIdp.Domain.Exports.ExportJob> JobAsync(Guid documentId, bool queued)
        {
            var job = BoldIdp.Domain.Exports.ExportJob.CreatePending(documentId, "Invoice", "m", "1", Guid.NewGuid().ToString(), "corr", "{}", "HASH", "u", now);
            if (queued) job.Queue(now);
            await rig.Exports.SaveAsync(job);
            return job;
        }

        var (pending, queued, kept, delivered) = (await JobAsync(document.Id, false), await JobAsync(document.Id, true), await JobAsync(other.Id, true), await JobAsync(document.Id, true));
        delivered.StartExecution(now);
        delivered.MarkExported(now);

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Equal([document.Id], result.Deleted);
        foreach (var job in new[] { pending, queued })
        {
            Assert.Equal((BoldIdp.Domain.Exports.ExportStatus.FailedPermanent, "Document was deleted", 0), (job.Status, job.FailureReason, job.Attempts));
            Assert.Contains(await rig.ExportEvents.GetByExportJobAsync(job.Id), e => e.Detail == "Document was deleted");
        }

        Assert.Equal(BoldIdp.Domain.Exports.ExportStatus.Queued, kept.Status);
        Assert.Equal(BoldIdp.Domain.Exports.ExportStatus.Exported, delivered.Status);
    }

    [Fact]
    public async Task Each_delete_writes_one_document_audit_event_with_who_and_which_file()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.Completed);

        await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        var entry = Assert.Single(await rig.AuditAsync());
        Assert.Equal(AdminAuditActions.DocumentDeleted, entry.Action);
        Assert.Equal(AdminAuditCategories.Document, entry.Category);
        Assert.Equal("Asha Verma", entry.ActorName);
        Assert.Equal("Document", entry.TargetType);
        Assert.Equal(document.Id.ToString(), entry.TargetId);
        Assert.Equal("invoice.pdf", entry.TargetName);
    }

    [Theory]
    [InlineData(DocumentStatus.Processing)]
    [InlineData(DocumentStatus.Uploaded)]
    public async Task A_document_still_processing_is_skipped_and_kept(DocumentStatus status)
    {
        var rig = new Rig();
        var document = await rig.AddAsync(status);

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Empty(result.Deleted);
        Assert.Equal(DocumentDeleteService.ProcessingReason, Assert.Single(result.Skipped).Reason);
        Assert.NotNull(await rig.Documents.GetByIdAsync(document.Id));
        Assert.Single(rig.Files.Files);
        Assert.Empty(await rig.AuditAsync());
    }

    [Fact]
    public async Task A_document_someone_is_reviewing_is_skipped_and_kept()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.ReviewRequired);
        var review = await rig.AddReviewAsync(document, inReview: true);

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Equal(DocumentDeleteService.InReviewReason, Assert.Single(result.Skipped).Reason);
        Assert.NotNull(await rig.Documents.GetByIdAsync(document.Id));
        Assert.NotNull(await rig.Reviews.GetAsync(Tenant, review.Id));
        Assert.NotNull(await rig.Extractions.GetByDocumentIdAsync(document.Id));
    }

    [Fact]
    public async Task Another_tenants_document_is_reported_as_not_found_and_kept()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.Completed, tenant: Guid.NewGuid());

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Equal(DocumentDeleteService.NotFoundReason, Assert.Single(result.Skipped).Reason);
        Assert.NotNull(await rig.Documents.GetByIdAsync(document.Id));
        Assert.Single(rig.Files.Files);
    }

    [Fact]
    public async Task An_unknown_id_is_reported_as_not_found()
    {
        var rig = new Rig();
        var missing = Guid.NewGuid();

        var result = await rig.Service.DeleteAsync(Tenant, [missing], Actor, default);

        Assert.Equal(new DocumentDeleteSkip(missing, DocumentDeleteService.NotFoundReason), Assert.Single(result.Skipped));
    }

    [Fact]
    public async Task A_mixed_selection_deletes_what_it_can_and_lists_the_rest()
    {
        var rig = new Rig();
        var done = await rig.AddAsync(DocumentStatus.Completed);
        var busy = await rig.AddAsync(DocumentStatus.Processing);
        var failed = await rig.AddAsync(DocumentStatus.Failed);

        var result = await rig.Service.DeleteAsync(Tenant, [done.Id, busy.Id, failed.Id, done.Id], Actor, default);

        Assert.Equal([done.Id, failed.Id], result.Deleted);
        Assert.Equal(busy.Id, Assert.Single(result.Skipped).DocumentId);
        Assert.Equal(2, (await rig.AuditAsync()).Count);
    }

    [Fact]
    public async Task When_the_file_cannot_be_removed_the_data_is_still_deleted_and_the_file_is_reported()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.Completed);
        rig.Files.Fail = true;

        var result = await rig.Service.DeleteAsync(Tenant, [document.Id], Actor, default);

        Assert.Equal([document.Id], result.Deleted);
        Assert.Equal([document.Id], result.FilesNotRemoved);
        Assert.Null(await rig.Documents.GetByIdAsync(document.Id));
        Assert.Equal("The stored file could not be removed.", Assert.Single(await rig.AuditAsync()).Details);
    }

    [Fact]
    public void Review_audit_entries_are_kept_because_the_service_cannot_reach_them()
    {
        // Review audit is append-only and signed; delete keeps it by having no dependency on its store at all.
        Assert.DoesNotContain(typeof(DocumentDeleteService).GetConstructors().Single().GetParameters(),
            p => p.ParameterType == typeof(BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository));
    }

    [Fact]
    public void Document_deleted_is_in_the_document_audit_category()
    {
        Assert.Equal(AdminAuditCategories.Document, AdminAuditActions.CategoryOf(AdminAuditActions.DocumentDeleted));
        Assert.Contains(AdminAuditCategories.Document, AdminAuditCategories.All);
    }

    [Fact]
    public async Task In_memory_stores_delete_and_report_whether_anything_was_there()
    {
        var rig = new Rig();
        var document = await rig.AddAsync(DocumentStatus.Completed);

        Assert.Equal(1, await rig.Extractions.DeleteByDocumentIdAsync(document.Id));
        Assert.Equal(0, await rig.Extractions.DeleteByDocumentIdAsync(document.Id));
        Assert.True(await rig.Documents.DeleteAsync(document.Id));
        Assert.False(await rig.Documents.DeleteAsync(document.Id));
    }
}
