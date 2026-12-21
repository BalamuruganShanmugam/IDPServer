namespace BoldIdp.Domain.Reviews;

/// <summary>Domain events of S-004R §3.2. Payload carries what the audit trail needs (§8).</summary>
public abstract record ReviewDomainEvent
{
    protected ReviewDomainEvent(Guid reviewId, Guid tenantId, Guid? actorId, DateTime occurredAt)
    {
        ReviewId = reviewId;
        TenantId = tenantId;
        ActorId = actorId;
        OccurredAt = occurredAt;
    }

    public Guid ReviewId { get; }

    public Guid TenantId { get; }

    /// <summary>Acting user; null for system-originated events.</summary>
    public Guid? ActorId { get; }

    public DateTime OccurredAt { get; }

    /// <summary>Correlation id of the request that raised the event. Stamped when the event is published so asynchronous consumers (S-009A Export Runtime) keep the trail; null on events that never left the aggregate.</summary>
    public string? CorrelationId { get; init; }
}

public sealed record ReviewCreated(Guid reviewId, Guid tenantId, Guid DocumentId, Guid ExtractionId, ReviewReason PrimaryReason, IReadOnlyList<ReviewReason> Reasons, ReviewSummary InitialSummary, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, null, occurredAt);

public sealed record ReviewAssigned(Guid reviewId, Guid tenantId, Guid? actor, Guid AssignedTo, DateTime occurredAt, string? Notes = null)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

public sealed record ReviewReassigned(Guid reviewId, Guid tenantId, Guid? actor, Guid? PreviousReviewer, Guid NewReviewer, string Reason, DateTime occurredAt, string? Notes = null)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

public sealed record ReviewStarted(Guid reviewId, Guid tenantId, Guid actor, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

public sealed record ReviewLocked(Guid reviewId, Guid tenantId, Guid actor, DateTime ExpiresAt, bool Renewed, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt)
{
    public Guid? SessionId { get; init; }

    public long Generation { get; init; }

    /// <summary>Set when this grant took over a lock that had expired without being released ("taken over").</summary>
    public Guid? TakenOverFrom { get; init; }

    public long? PreviousGeneration { get; init; }
}

public sealed record ReviewUnlocked(Guid reviewId, Guid tenantId, Guid actor, Guid PreviousOwner, bool Forced, bool Expired, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt)
{
    /// <summary>exit, logout, pageClose, admin, expired or inactivity.</summary>
    public string? Reason { get; init; }
}

public sealed record ReviewDraftSaved(Guid reviewId, Guid tenantId, Guid actor, int ChangedFieldCount, string? NotesBefore, string? NotesAfter, ReviewSummary UpdatedSummary, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>One per changed field, with before/after values (S-004R §8.3).</summary>
public sealed record FieldModified(Guid reviewId, Guid tenantId, Guid actor, Guid FieldId, string FieldName, string? BeforeValue, string? AfterValue, string? BeforeStatus, string? AfterStatus, string? BeforeLocationMetadata, string? AfterLocationMetadata, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>Reviewer intent: the extracted value was confirmed unchanged. Raised next to <see cref="FieldModified"/>, which is kept for replay and existing consumers.</summary>
public sealed record FieldValidated(Guid reviewId, Guid tenantId, Guid actor, Guid FieldId, string FieldName, string? BeforeValue, string? AfterValue, string? BeforeStatus, string? AfterStatus, string? BeforeLocationMetadata, string? AfterLocationMetadata, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>Reviewer intent: the extracted value was changed. Raised next to <see cref="FieldModified"/>, which is kept for replay and existing consumers.</summary>
public sealed record FieldCorrected(Guid reviewId, Guid tenantId, Guid actor, Guid FieldId, string FieldName, string? BeforeValue, string? AfterValue, string? BeforeStatus, string? AfterStatus, string? BeforeLocationMetadata, string? AfterLocationMetadata, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>
/// Extension point for the future Integration Runtime (S-009): raised once when an approval completes the review and the
/// document is released as reviewed. It carries what a subscriber needs and triggers no processing itself. A rejection never raises it.
/// </summary>
public sealed record ReviewCompleted(Guid reviewId, Guid tenantId, Guid actor, Guid DocumentId, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

public sealed record ReviewApproved(Guid reviewId, Guid tenantId, Guid actor, ReviewSummary FinalSummary, string? ApprovalNotes, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>A reviewer with override permission approved a review although error-severity rules failed.</summary>
public sealed record ReviewApprovalOverridden(Guid reviewId, Guid tenantId, Guid actor, string Reason, IReadOnlyList<ApprovalRuleIssue> Issues, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

public sealed record ReviewRejected(Guid reviewId, Guid tenantId, Guid actor, string Reason, string Notes, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, actor, occurredAt);

/// <summary>The system closed the review because the document's schema changed; the document is processed again. No actor.</summary>
public sealed record ReviewSuperseded(Guid reviewId, Guid tenantId, ReviewStatus StatusBefore, string Reason, string Notes, DateTime occurredAt)
    : ReviewDomainEvent(reviewId, tenantId, null, occurredAt);
