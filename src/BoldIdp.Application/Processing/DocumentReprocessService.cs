using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain;
using BoldIdp.Domain.Processing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.Application.Processing;

public sealed record ReprocessSkip(Guid DocumentId, string Reason);

public sealed record ReprocessResult(IReadOnlyList<Guid> Queued, IReadOnlyList<ReprocessSkip> Skipped);

/// <summary>Groups of documents the Documents list can reprocess in one go, across all pages.</summary>
public static class ReprocessScopes
{
    /// <summary>Documents not matched to any schema (type Unknown), typically after a schema was added.</summary>
    public const string Unclassified = "unclassified";

    public const string Failed = "failed";

    /// <summary>Every document in review, failed or rejected.</summary>
    public const string NotApproved = "notApproved";

    public static readonly IReadOnlyList<string> All = [Unclassified, Failed, NotApproved];

    public static bool IsKnown(string? scope) => All.Any(s => string.Equals(s, scope, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Manual reprocess of documents in review or whose processing failed. Typical use: a schema was added or deleted and
/// the documents should be classified against the current schemas. By default the saved extraction is reused (no OCR); with
/// <c>reextract</c> OCR and extraction run again. An open review is closed as "replaced" (not rejected) and the document gets a fresh one.
/// Approved, archived and rejected documents, documents already processing, and documents another person is reviewing are skipped with a reason.
/// </summary>
public sealed class DocumentReprocessService
{
    public const int MaxDocumentsPerRequest = 500;

    public const string ApprovedReason = "Approved documents are not reprocessed.";
    public const string RejectedReason = "Rejected documents are not reprocessed.";
    public const string ProcessingReason = "The document is already being processed.";
    public const string InReviewByAnotherReason = "Another person is reviewing this document. Try again when they are finished.";
    public const string NotFoundReason = "Document not found.";
    public const string NotAllowedReason = "This document cannot be reprocessed in its current state.";

    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IReviewRepository _reviews;
    private readonly ReviewLockService _locks;
    private readonly ReviewEventDrain _drain;
    private readonly IProcessingJobRepository _jobs;
    private readonly IBackgroundJobQueue _queue;
    private readonly ILogger<DocumentReprocessService> _logger;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    public DocumentReprocessService(BoldIdp.Domain.IDocumentRepository documents, IReviewRepository reviews, ReviewLockService locks, ReviewEventDrain drain,
        IProcessingJobRepository jobs, IBackgroundJobQueue queue, ILogger<DocumentReprocessService>? logger = null,
        BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _scope = scope;
        _documents = documents;
        _reviews = reviews;
        _locks = locks;
        _drain = drain;
        _jobs = jobs;
        _queue = queue;
        _logger = logger ?? NullLogger<DocumentReprocessService>.Instance;
    }

    /// <summary>The schemas the caller may reprocess documents of. Documents outside them are treated as not existing (D-06).</summary>
    private async Task<BoldIdp.Application.Identity.SchemaAccess> AccessAsync(CancellationToken ct) =>
        _scope is null ? BoldIdp.Application.Identity.SchemaAccess.All : await _scope.ForAsync(BoldIdp.Application.Identity.DocumentPermissions.Classify, ct);

    /// <summary>The documents of a scope that can be reprocessed now (in review, failed or rejected; never approved or processing).</summary>
    public async Task<IReadOnlyList<Guid>> CandidatesAsync(Guid tenantId, string scope, CancellationToken ct)
    {
        var access = await AccessAsync(ct);
        var documents = (await _documents.GetAllAsync(ct))
            .Where(d => BoldIdp.Application.Documents.DocumentScope.Covers(access, d))
            .Where(d => TenantGuard.EnsureTenant(d.TenantId) == tenantId)
            .Where(d => d.Status is DocumentStatus.ReviewRequired or DocumentStatus.Failed)
            .Where(d => DocumentFailureInfo.FileLevelReason(d) is null);
        documents = scope.ToLowerInvariant() switch
        {
            "unclassified" => documents.Where(d => d.Status != DocumentStatus.Failed && IsUnclassified(d)),
            "failed" => documents.Where(d => d.Status == DocumentStatus.Failed),
            _ => documents
        };
        return documents.OrderBy(d => d.UploadedAtUtc).Select(d => d.Id).ToList();
    }

    private static bool IsUnclassified(DocumentContext d) =>
        string.IsNullOrWhiteSpace(d.DocumentType) || string.Equals(d.DocumentType.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="viewerId"/> is the signed-in user, whose own review lock does not stop the request.</summary>
    public async Task<ReprocessResult> RequestAsync(Guid tenantId, IReadOnlyCollection<Guid> documentIds, bool reextract, string? actor, CancellationToken ct, string? viewerId = null)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        var queued = new List<Guid>();
        var skipped = new List<ReprocessSkip>();
        foreach (var id in documentIds.Distinct())
        {
            try
            {
                var reason = await RequestOneAsync(tenantId, id, reextract, actor, viewerId, ct);
                if (reason is null) queued.Add(id);
                else skipped.Add(new ReprocessSkip(id, reason));
            }
            catch (BoldIdp.Domain.Reviews.ReviewDomainException ex) when (ex.Kind == BoldIdp.Domain.Reviews.ReviewFailureKind.LockNotHeld)
            {
                skipped.Add(new ReprocessSkip(id, InReviewByAnotherReason));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Manual reprocess of DocumentId={DocumentId} failed.", id);
                skipped.Add(new ReprocessSkip(id, NotAllowedReason));
            }
        }

        _logger.LogInformation("Manual reprocess requested by {Actor}: {Queued} queued, {Skipped} skipped, reextract={Reextract}.", actor ?? "unknown", queued.Count, skipped.Count, reextract);
        return new ReprocessResult(queued, skipped);
    }

    /// <summary>Null when queued, otherwise why the document was skipped.</summary>
    private async Task<string?> RequestOneAsync(Guid tenantId, Guid documentId, bool reextract, string? actor, string? viewerId, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(documentId, ct);
        if (document is null || !BoldIdp.Application.Documents.DocumentScope.Covers(await AccessAsync(ct), document)) return NotFoundReason;
        switch (document.Status)
        {
            case DocumentStatus.Completed or DocumentStatus.Archived:
                return ApprovedReason;
            case DocumentStatus.Rejected:
                return RejectedReason;
            case DocumentStatus.Processing or DocumentStatus.Uploaded:
                return ProcessingReason;
            case DocumentStatus.Failed when DocumentFailureInfo.FileLevelReason(document) is { } fileReason:
                // IDP-273473: a blank or corrupted file reads the same on every attempt; only a new upload helps.
                return fileReason.NextStep;
        }

        var notes = reextract
            ? "Reprocessed manually with OCR and extraction run again."
            : "Reprocessed manually: classified again against the current schemas from the saved extraction.";

        // In review: close the review as replaced. The drain sends the document back to processing and the review consumer queues the job.
        if (document.Status == DocumentStatus.ReviewRequired)
        {
            var active = (await _reviews.GetByDocumentIdAsync(tenantId, documentId, ct))
                .Where(r => r.ReviewStatus is ReviewStatus.NeedsReview or ReviewStatus.InReview)
                .OrderByDescending(r => r.CreatedAt)
                .FirstOrDefault();
            if (active is not null)
            {
                var closed = await _locks.RunExclusiveAsync(active.TenantId, active.Id, async (current, now) =>
                {
                    if (current.ReviewStatus is not (ReviewStatus.NeedsReview or ReviewStatus.InReview)) return false;
                    // Replacing the review drops the corrections of the person who is working on it.
                    BoldIdp.Application.Documents.OlderReviewAddressLock.EnsureNotHeldByAnother([current], viewerId, now);
                    current.CloseForReprocess(reextract, notes, now);
                    await _reviews.UpdateAsync(current, ct);
                    await _drain.DrainAsync(current, BoldIdp.SharedKernel.CorrelationContext.Current is { Length: > 0 } c ? c : Guid.NewGuid().ToString("N"), ct);
                    return true;
                }, ct);
                return closed ? null : NotAllowedReason;
            }
        }

        // Processing failed (or in review without an open review): send it back to processing and queue the job directly.
        if (!document.CanTransitionTo(DocumentStatus.Processing)) return NotAllowedReason;
        document.TransitionTo(DocumentStatus.Processing);
        document.CurrentStage = ProcessingStage.ReprocessRequired;
        document.Progress = 0;
        document.AddAudit(HistoryEventTypes.ReprocessRequested, actor, metadata: new Dictionary<string, string>
        {
            ["reason"] = reextract ? BoldIdp.Domain.Reviews.Review.ManualReextractReason : BoldIdp.Domain.Reviews.Review.ManualReprocessReason,
            ["notes"] = notes
        });
        await _documents.UpsertAsync(document, ct);

        var job = new DocumentProcessingJob
        {
            DocumentId = documentId,
            Status = "Queued",
            CurrentStage = reextract ? "Queued" : ManualReprocess.ReclassifyStage,
            Progress = 0
        };
        await _jobs.SaveAsync(job, ct);
        await _queue.QueueAsync(job.JobId, ct);
        return null;
    }
}
