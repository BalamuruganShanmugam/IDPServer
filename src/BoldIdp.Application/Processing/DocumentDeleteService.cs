using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using IDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using StorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;

namespace BoldIdp.Application.Processing;

public sealed record DocumentDeleteSkip(Guid DocumentId, string Reason);

/// <summary>
/// Result of a delete request. <see cref="FilesNotRemoved"/> lists deleted documents whose stored file could not be removed
/// (for example the storage was unreachable); their data is gone and the orphaned file is reported in the log.
/// </summary>
public sealed record DocumentDeleteResult(IReadOnlyList<Guid> Deleted, IReadOnlyList<DocumentDeleteSkip> Skipped, IReadOnlyList<Guid> FilesNotRemoved);

/// <summary>
/// Permanent delete of documents. For each document: its reviews (which hold the field values), its extraction results and the
/// document record (OCR, classification, extracted values, review fields, history) and the record of the uploaded file are removed,
/// then the stored original file.
/// Its exports that still wait are stopped and never sent; one that is being sent at that moment finishes.
/// Kept: the review audit entries (append-only and signed by design, with no update or delete), export and delivery history,
/// and data already delivered to destinations (owned by those systems). Each delete writes one admin audit event.
/// Documents still processing or being reviewed are skipped with a reason, as are documents of another tenant or outside the caller's schemas.
/// </summary>
public sealed class DocumentDeleteService
{
    public const int MaxDocumentsPerRequest = 500;

    public const string NotFoundReason = "Document not found.";
    public const string ProcessingReason = "The document is still being processed. Wait until it finishes, then delete it.";
    public const string InReviewReason = "Someone is reviewing this document. Wait until the review is finished or released, then delete it.";
    public const string FailedReason = "The document could not be deleted. Try again.";

    private readonly IDocumentRepository _documents;
    private readonly IDocumentExtractionRepository _extractions;
    private readonly IReviewRepository _reviews;
    private readonly StorageService _storage;
    private readonly AdminAuditLog? _audit;
    private readonly ILogger<DocumentDeleteService> _logger;
    private readonly IExportJobRepository? _exports;
    private readonly IExportEventRepository? _exportEvents;
    private readonly IExportExecutionLock? _exportLock;
    private readonly TimeProvider _time;
    private readonly ICallerSchemaScope? _scope;
    private readonly BoldIdp.Application.Abstractions.Repositories.IDocumentRepository? _records;

    public DocumentDeleteService(IDocumentRepository documents, IDocumentExtractionRepository extractions, IReviewRepository reviews, StorageService storage,
        AdminAuditLog? audit = null, ILogger<DocumentDeleteService>? logger = null,
        IExportJobRepository? exports = null, IExportEventRepository? exportEvents = null, IExportExecutionLock? exportLock = null, TimeProvider? time = null,
        ICallerSchemaScope? scope = null, BoldIdp.Application.Abstractions.Repositories.IDocumentRepository? records = null)
    {
        _scope = scope;
        _documents = documents;
        _extractions = extractions;
        _reviews = reviews;
        _storage = storage;
        _audit = audit;
        _exports = exports;
        _exportEvents = exportEvents;
        _exportLock = exportLock;
        _time = time ?? TimeProvider.System;
        _records = records;
        _logger = logger ?? NullLogger<DocumentDeleteService>.Instance;
    }

    public async Task<DocumentDeleteResult> DeleteAsync(Guid tenantId, IReadOnlyCollection<Guid> documentIds, AdminActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        var deleted = new List<Guid>();
        var skipped = new List<DocumentDeleteSkip>();
        var filesNotRemoved = new List<Guid>();
        foreach (var id in documentIds.Distinct())
        {
            try
            {
                var outcome = await DeleteOneAsync(tenantId, id, actor, ct);
                if (outcome.Reason is not null)
                {
                    skipped.Add(new DocumentDeleteSkip(id, outcome.Reason));
                    continue;
                }

                deleted.Add(id);
                if (!outcome.FileRemoved) filesNotRemoved.Add(id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Delete of DocumentId={DocumentId} failed.", id);
                skipped.Add(new DocumentDeleteSkip(id, FailedReason));
            }
        }

        _logger.LogInformation("Document delete requested by {Actor}: {Deleted} deleted, {Skipped} skipped, {Orphans} stored files not removed.",
            actor.Name, deleted.Count, skipped.Count, filesNotRemoved.Count);
        return new DocumentDeleteResult(deleted, skipped, filesNotRemoved);
    }

    /// <summary>The schemas the caller may delete documents of. Documents outside them are treated as not existing (D-06).</summary>
    private async Task<BoldIdp.Application.Identity.SchemaAccess> AccessAsync(CancellationToken ct) =>
        _scope is null ? BoldIdp.Application.Identity.SchemaAccess.All : await _scope.ForAsync(BoldIdp.Application.Identity.DocumentPermissions.Upload, ct);

    private async Task<(string? Reason, bool FileRemoved)> DeleteOneAsync(Guid tenantId, Guid documentId, AdminActor actor, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(documentId, ct);
        // Another tenant's document is reported as not found, so its existence is not revealed.
        if (document is null || TenantGuard.EnsureTenant(document.TenantId) != tenantId) return (NotFoundReason, false);
        if (!BoldIdp.Application.Documents.DocumentScope.Covers(await AccessAsync(ct), document)) return (NotFoundReason, false);
        if (document.Status is DocumentStatus.Processing or DocumentStatus.Uploaded) return (ProcessingReason, false);

        var reviews = await _reviews.GetByDocumentIdAsync(tenantId, documentId, ct);
        if (reviews.Any(r => r.ReviewStatus == ReviewStatus.InReview)) return (InReviewReason, false);

        var storagePath = document.StoragePath;
        var name = string.IsNullOrWhiteSpace(document.DisplayFileName) ? document.OriginalFileName : document.DisplayFileName;

        // Data first, then the file: if the file cannot be removed the document is still fully gone from Bold IDP.
        foreach (var review in reviews) await _reviews.DeleteAsync(tenantId, review.Id, ct);
        await _extractions.DeleteByDocumentIdAsync(documentId, ct);
        // Before the document: if this fails, the document is still found and the delete can be tried again.
        if (_records is not null) await _records.DeleteAsync(documentId, ct);
        await _documents.DeleteAsync(documentId, ct);
        // After the document: an export that starts or is created from now on finds no document and stops by itself (ExportExecutor).
        await StopExportsAsync(documentId, ct);

        var fileRemoved = true;
        if (!string.IsNullOrWhiteSpace(storagePath))
        {
            try
            {
                await _storage.DeleteAsync(storagePath, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                fileRemoved = false;
                _logger.LogError(ex, "DocumentId={DocumentId} was deleted but its stored file {StoragePath} could not be removed; remove it manually.", documentId, storagePath);
            }
        }

        if (_audit is not null)
        {
            await _audit.WriteAsync(AdminAuditActions.DocumentDeleted, actor, AuditTarget.ForDocument(documentId, name),
                fileRemoved ? null : "The stored file could not be removed.", ct);
        }

        return (null, fileRemoved);
    }

    private async Task StopExportsAsync(Guid documentId, CancellationToken ct)
    {
        if (_exports is null || _exportEvents is null || _exportLock is null) return;
        foreach (var candidate in (await _exports.GetByDocumentAsync(documentId, ct)).Where(job => job.IsWaiting))
        {
            using var held = _exportLock.TryAcquire(candidate.Id);
            if (held is null || await _exports.GetAsync(candidate.Id, ct) is not { IsWaiting: true } job) continue; // being sent now
            await StopAsync(_exports, _exportEvents, job, _time.GetUtcNow(), ct);
        }
    }

    internal static async Task StopAsync(IExportJobRepository jobs, IExportEventRepository events, ExportJob job, DateTimeOffset now, CancellationToken ct)
    {
        job.StopDocumentDeleted(now);
        await jobs.SaveAsync(job, ct);
        await events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.MarkedPermanentFailure, job.CorrelationId, now, ExportJob.DocumentDeleted), ct);
    }
}
