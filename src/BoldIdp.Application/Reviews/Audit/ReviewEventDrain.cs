using Microsoft.Extensions.Logging;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>
/// Hands approved/rejected outcomes to downstream consumers asynchronously (S-004R §9.2, T-08.4.1). The HTTP response never
/// waits for a consumer. Phase 1 is an in-process queue (D-S004R-08-03).
/// </summary>
public interface IReviewEventPublisher
{
    Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default);
}

/// <summary>Read side of the publisher; consumed by <see cref="ReviewEventConsumerHostedService"/> (D-S004R-08-03).</summary>
public interface IReviewEventSource
{
    IAsyncEnumerable<ReviewDomainEvent> ReadAllAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Event drain of D-S004R-07-02: after the aggregate is saved, extract its events, append them to the audit store,
/// clear them, and then publish the approved/rejected outcomes. If the audit append fails the events stay on the aggregate
/// and the exception propagates, so the caller reports the operation as failed.
/// </summary>
public sealed class ReviewEventDrain
{
    private readonly IReviewAuditRepository _audit;
    private readonly IReviewEventPublisher _publisher;
    private readonly IReviewFailedEventStore? _failed;
    private readonly IReviewEventRetryPolicy? _policy;
    private readonly Microsoft.Extensions.Logging.ILogger<ReviewEventDrain>? _logger;
    private readonly IAuditIntegrityService _integrity;
    private readonly IAuditRequestContext? _context;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;

    public ReviewEventDrain(IReviewAuditRepository audit, IReviewEventPublisher publisher, IAuditIntegrityService integrity, IReviewFailedEventStore? failedEvents = null, IReviewEventRetryPolicy? retryPolicy = null, Microsoft.Extensions.Logging.ILogger<ReviewEventDrain>? logger = null, IAuditRequestContext? requestContext = null, BoldIdp.Domain.IDocumentRepository? documents = null)
    {
        _documents = documents;
        _integrity = integrity ?? throw new ArgumentNullException(nameof(integrity));
        _context = requestContext;
        _audit = audit;
        _publisher = publisher;
        _failed = failedEvents;
        _policy = retryPolicy;
        _logger = logger;
    }

    public async Task DrainAsync(Review review, string correlationId, CancellationToken cancellationToken = default)
    {
        var events = review.DomainEvents.ToList();
        if (events.Count == 0)
        {
            return;
        }

        // Audit-then-acknowledge per event: a failure leaves the remaining events on the aggregate, and a retry
        // (DrainAsync is called again at the start of every mutating handler) resumes without repeating audited events (D-S004R-08-03).
        foreach (var e in events)
        {
            var entry = ReviewAuditMapper.ToAudit(e, correlationId);
            if (_context is not null)
            {
                // Name/role describe the authenticated caller, so they are only recorded when the caller is the event's actor.
                var meta = new Dictionary<string, string>(entry.Metadata);
                if (_context.IpAddress is { Length: > 0 } ip) meta[ReviewAuditMapper.IpAddressKey] = ip;
                if (e.ActorId is not null && e.ActorId == _context.UserId)
                {
                    if (_context.UserName is { Length: > 0 } name) meta[ReviewAuditMapper.ActorNameKey] = name;
                    if (_context.Role is { Length: > 0 } role) meta[ReviewAuditMapper.ActorRoleKey] = role;
                }

                entry = entry with { Metadata = meta };
            }

            if (e is ReviewRejected)
            {
                // A rejection has no ReviewCompleted domain event, but its audit trail has always recorded the completion right before the decision.
                // Approval now raises the real ReviewCompleted event, which is audited in order by the mapper.
                var completed = entry with
                {
                    Id = Guid.NewGuid(),
                    EventType = BoldIdp.Domain.HistoryEventTypes.ReviewCompleted,
                    FieldId = null,
                    Signature = null,
                    SignatureKeyId = null,
                    Metadata = new Dictionary<string, string>(entry.Metadata) { ["decision"] = "Rejected" }
                };
                await _audit.StoreAuditAsync(_integrity.Sign(completed), cancellationToken);
            }

            await _audit.StoreAuditAsync(_integrity.Sign(entry), cancellationToken);

            // S-00DS: Document.Status is the canonical lifecycle state, so a review decision updates it before the event is acknowledged.
            // Idempotent: a replay finds the document already in the target state and changes nothing.
            if (e is ReviewApproved or ReviewRejected)
            {
                await SyncDocumentStatusAsync(review, e is ReviewApproved, cancellationToken);
            }

            // A schema change sends the document straight back to processing: it is never shown as Rejected.
            if (e is ReviewSuperseded superseded)
            {
                await SendBackForProcessingAsync(review, superseded, cancellationToken);
            }

            review.AcknowledgeDomainEvent(e);

            // ReviewCompleted is published so the Export Runtime (S-009A) can subscribe; existing consumers ignore it.
            if (e is ReviewCompleted or ReviewApproved or ReviewRejected or ReviewSuperseded)
            {
                await PublishOrRecordAsync(e with { CorrelationId = correlationId }, correlationId, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Schema change: the document moves from review to Processing (stage ReprocessRequired) with a "Reprocessing Requested" history entry;
    /// the review consumer queues the processing job. Idempotent: a document already processing is left as it is.
    /// </summary>
    private async Task SendBackForProcessingAsync(Review review, ReviewSuperseded superseded, CancellationToken cancellationToken)
    {
        if (_documents is null)
        {
            return;
        }

        var document = await _documents.GetByIdAsync(review.DocumentId, cancellationToken);
        if (document is null || document.Status == BoldIdp.Domain.DocumentStatus.Processing)
        {
            return;
        }

        if (!document.CanTransitionTo(BoldIdp.Domain.DocumentStatus.Processing))
        {
            _logger?.LogWarning("Review {ReviewId}: document {DocumentId} stays {Status}; it cannot go back to processing.", review.Id, document.Id, document.Status);
            return;
        }

        try
        {
            document.TransitionTo(BoldIdp.Domain.DocumentStatus.Processing);
        }
        catch (BoldIdp.Domain.DocumentLifecycleException ex)
        {
            _logger?.LogWarning(ex, "Review {ReviewId}: document {DocumentId} not sent back to processing.", review.Id, document.Id);
            return;
        }

        document.CurrentStage = BoldIdp.Domain.ProcessingStage.ReprocessRequired;
        document.Progress = 0;
        document.AddAudit(BoldIdp.Domain.HistoryEventTypes.ReprocessRequested, null, metadata: new Dictionary<string, string> { ["reason"] = superseded.Reason, ["notes"] = superseded.Notes });
        await _documents.UpsertAsync(document, cancellationToken);
    }

    private async Task SyncDocumentStatusAsync(Review review, bool approved, CancellationToken cancellationToken)
    {
        if (_documents is null)
        {
            return;
        }

        var document = await _documents.GetByIdAsync(review.DocumentId, cancellationToken);
        if (document is null)
        {
            _logger?.LogWarning("Orphan review {ReviewId}: document {DocumentId} not found; status not synchronised.", review.Id, review.DocumentId);
            return;
        }

        if (approved)
        {
            WriteBackApprovedFields(review, document);
        }

        var status = approved ? BoldIdp.Domain.DocumentStatus.Completed : BoldIdp.Domain.DocumentStatus.Rejected;
        if (document.Status == status)
        {
            if (approved)
            {
                await _documents.UpsertAsync(document, cancellationToken);
            }

            return;
        }

        if (!document.CanTransitionTo(status))
        {
            _logger?.LogWarning("Review {ReviewId}: document {DocumentId} stays {Status}; transition to {Target} is not allowed.", review.Id, document.Id, document.Status, status);
            if (approved)
            {
                await _documents.UpsertAsync(document, cancellationToken);
            }

            return;
        }

        // A rejected review moves the document to the Rejected repository status; it can be sent back to Processing.
        try
        {
            document.TransitionTo(status);
        }
        catch (BoldIdp.Domain.DocumentLifecycleException ex)
        {
            // Existing data without classification/schema metadata is reported, never auto-corrected (S005R FR-1.3, FR-8).
            _logger?.LogWarning(ex, "Review {ReviewId}: document {DocumentId} lifecycle not advanced.", review.Id, document.Id);
            return;
        }
        document.CurrentStage = approved ? BoldIdp.Domain.ProcessingStage.Approved : BoldIdp.Domain.ProcessingStage.Rejected;
        document.Progress = approved ? 100 : 80;
        document.ReviewCompletedAtUtc = DateTimeOffset.UtcNow;
        document.AddAudit(approved ? BoldIdp.Domain.HistoryEventTypes.ReviewApproved : BoldIdp.Domain.HistoryEventTypes.ReviewRejected, review.CompletedBy?.ToString());
        await _documents.UpsertAsync(document, cancellationToken);
    }

    // The approved values become the document's stored extraction, so the repository and extraction views match the review.
    // Idempotent: the same approved fields are written on a replay. Only reviewer-approved fields known to the extraction are touched.
    private static void WriteBackApprovedFields(Review review, BoldIdp.Domain.DocumentContext document)
    {
        var extraction = document.ExtractionResult;
        if (extraction is null || review.ApprovedData is null)
        {
            return;
        }

        var approved = review.ApprovedData.Fields.ToDictionary(f => f.Id);
        foreach (var field in extraction.DetailedFields)
        {
            if (approved.TryGetValue(field.Id, out var value))
            {
                field.Value = value.FieldValue;
                field.Confidence = value.Confidence;
                field.Source = value.Source;
                field.LocationMetadata = value.LocationMetadata;
            }
        }

        extraction.Fields = BoldIdp.Domain.ExtractedFieldNaming.ToFieldMap(extraction.DetailedFields);
    }

    // The audit entry is already stored and the event acknowledged, so a publish failure must not vanish: record the event with
    // its failure evidence for retry (D-S004R-08-04). Without a store the exception propagates (never silent).
    private async Task PublishOrRecordAsync(ReviewDomainEvent e, string correlationId, CancellationToken cancellationToken)
    {
        try
        {
            await _publisher.PublishAsync(e, cancellationToken);
        }
        catch (Exception ex) when (_failed is not null && !cancellationToken.IsCancellationRequested)
        {
            var record = new FailedEventRecord { Event = e, CorrelationId = correlationId, Error = ex.Message, ErrorType = ex.GetType().Name, Transient = _policy?.IsTransient(ex) ?? true };
            try
            {
                await _failed.RecordAsync(record, CancellationToken.None);
            }
            catch (Exception recordingFailure)
            {
                // D-S004R-08-05: recoverability cannot be guaranteed, so the request fails. The audit entry is already stored;
                // the critical log carries everything an operator needs to reconcile the event from the audit trail.
                var message = $"Review event {e.GetType().Name} (review {e.ReviewId}, tenant {e.TenantId}, correlation {correlationId}) was audited but could not be published ({ex.GetType().Name}: {ex.Message}) nor recorded for retry ({recordingFailure.GetType().Name}: {recordingFailure.Message}).";
                if (_logger is not null)
                {
                    Microsoft.Extensions.Logging.LoggerExtensions.LogCritical(_logger, recordingFailure, "{Message}", message);
                }

                throw new ReviewEventRecordingException(message, recordingFailure);
            }
        }
    }
}

/// <summary>Maps a domain event to an append-only audit entry (S-004R §8.1, §8.2). Correlation id is stored in the metadata.</summary>
public static class ReviewAuditMapper
{
    public const string CorrelationKey = "correlationId";
    public const string ActorNameKey = "actorName";
    public const string ActorRoleKey = "actorRole";
    public const string IpAddressKey = "ipAddress";

    public static ReviewAudit ToAudit(ReviewDomainEvent e, string correlationId)
    {
        var meta = new Dictionary<string, string> { [CorrelationKey] = correlationId };
        switch (e)
        {
            case ReviewCreated x:
                meta["documentId"] = x.DocumentId.ToString();
                meta["extractionId"] = x.ExtractionId.ToString();
                meta["primaryReason"] = x.PrimaryReason.ToString();
                meta["reasons"] = string.Join(",", x.Reasons);
                break;
            case ReviewAssigned x:
                meta["assignedTo"] = x.AssignedTo.ToString();
                if (x.Notes is not null) meta["notes"] = x.Notes;
                break;
            case ReviewReassigned x:
                meta["previousReviewer"] = x.PreviousReviewer?.ToString() ?? string.Empty;
                meta["newReviewer"] = x.NewReviewer.ToString();
                meta["reason"] = x.Reason;
                if (x.Notes is not null) meta["notes"] = x.Notes;
                break;
            case ReviewStarted:
                meta["statusBefore"] = nameof(ReviewStatus.NeedsReview);
                meta["statusAfter"] = nameof(ReviewStatus.InReview);
                break;
            case ReviewLocked x:
                meta["expiresAt"] = x.ExpiresAt.ToString("O");
                meta["renewed"] = x.Renewed.ToString();
                if (x.SessionId is { } sid) meta["sessionId"] = sid.ToString();
                if (x.Generation > 0) meta["lockGeneration"] = x.Generation.ToString();
                if (x.TakenOverFrom is { } from)
                {
                    meta["takenOverFrom"] = from.ToString();
                    meta["previousGeneration"] = x.PreviousGeneration?.ToString() ?? string.Empty;
                }

                break;
            case ReviewUnlocked x:
                meta["previousOwner"] = x.PreviousOwner.ToString();
                meta["forced"] = x.Forced.ToString();
                meta["expired"] = x.Expired.ToString();
                if (x.Reason is not null) meta["reason"] = x.Reason;
                break;
            case ReviewDraftSaved x:
                meta["changedFieldCount"] = x.ChangedFieldCount.ToString();
                meta["notesBefore"] = x.NotesBefore ?? string.Empty;
                meta["notesAfter"] = x.NotesAfter ?? string.Empty;
                meta["issueCount"] = x.UpdatedSummary.IssueCount.ToString();
                break;
            case FieldModified x:
                FillField(meta, x.FieldId, x.FieldName, x.BeforeValue, x.AfterValue, x.BeforeStatus, x.AfterStatus, x.BeforeLocationMetadata, x.AfterLocationMetadata);
                break;
            case FieldValidated x:
                FillField(meta, x.FieldId, x.FieldName, x.BeforeValue, x.AfterValue, x.BeforeStatus, x.AfterStatus, x.BeforeLocationMetadata, x.AfterLocationMetadata);
                break;
            case FieldCorrected x:
                FillField(meta, x.FieldId, x.FieldName, x.BeforeValue, x.AfterValue, x.BeforeStatus, x.AfterStatus, x.BeforeLocationMetadata, x.AfterLocationMetadata);
                break;
            case ReviewCompleted x:
                meta["decision"] = "Approved";
                meta["documentId"] = x.DocumentId.ToString();
                break;
            case ReviewApproved x:
                meta["statusBefore"] = nameof(ReviewStatus.InReview);
                meta["statusAfter"] = nameof(ReviewStatus.Approved);
                meta["issueCount"] = x.FinalSummary.IssueCount.ToString();
                meta["notes"] = x.ApprovalNotes ?? string.Empty;
                break;
            case ReviewApprovalOverridden x:
                meta["reason"] = x.Reason;
                meta["ruleIssueCount"] = x.Issues.Count.ToString();
                // Rule ids and field names only; field values stay out of the audit entry.
                meta["ruleIssues"] = string.Join("; ", x.Issues.Select(i => $"{i.RuleId}@{i.FieldName}"));
                break;
            case ReviewSuperseded x:
                meta["statusBefore"] = x.StatusBefore.ToString();
                meta["statusAfter"] = nameof(ReviewStatus.Superseded);
                meta["reason"] = x.Reason;
                meta["notes"] = x.Notes;
                break;
            case ReviewRejected x:
                meta["statusBefore"] = nameof(ReviewStatus.InReview);
                meta["statusAfter"] = nameof(ReviewStatus.Rejected);
                meta["reason"] = x.Reason;
                meta["notes"] = x.Notes;
                break;
        }

        return new ReviewAudit(Guid.NewGuid(), e.ReviewId, e.TenantId, e.GetType().Name, e.ActorId, DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc), meta)
        {
            FieldId = e switch { FieldModified fm => fm.FieldId, FieldValidated fv => fv.FieldId, FieldCorrected fc => fc.FieldId, _ => null }
        };
    }

    private static void FillField(Dictionary<string, string> meta, Guid fieldId, string fieldName, string? beforeValue, string? afterValue, string? beforeStatus, string? afterStatus, string? beforeLocation, string? afterLocation)
    {
        meta["fieldId"] = fieldId.ToString();
        meta["fieldName"] = fieldName;
        meta["beforeValue"] = beforeValue ?? string.Empty;
        meta["afterValue"] = afterValue ?? string.Empty;
        meta["beforeStatus"] = beforeStatus ?? string.Empty;
        meta["afterStatus"] = afterStatus ?? string.Empty;
        meta["beforeLocationMetadata"] = beforeLocation ?? string.Empty;
        meta["afterLocationMetadata"] = afterLocation ?? string.Empty;
    }
}
