namespace BoldIdp.Domain.Reviews;

/// <summary>Workflow state of a review (S-004R §1.3, §6).</summary>
public enum ReviewStatus
{
    NeedsReview = 0,
    InReview = 1,
    Approved = 2,
    Rejected = 3,

    /// <summary>
    /// Closed by the system because the document's schema changed: the document is processed again against the new schema and gets a
    /// fresh review. Not a reviewer decision, so it is neither approved nor rejected.
    /// </summary>
    Superseded = 4
}

/// <summary>Validation state of a single field (S-004R §1.3).</summary>
public enum FieldValidationStatus
{
    Validated = 0,
    NeedsReview = 1,
    Missing = 2,
    Modified = 3
}

/// <summary>
/// Explicit reviewer intent for one field (IDP-RV-002). Validate confirms the value as it stands and never changes it;
/// Correct supplies a new value. A change sent without an action keeps the legacy behaviour (same as the original is Validated, otherwise Corrected).
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ReviewFieldAction>))]
public enum ReviewFieldAction
{
    Validate = 0,
    Correct = 1
}

/// <summary>Why a review exists (S-004R §1.4).</summary>
public enum ReviewReason
{
    LowConfidence = 0,
    MissingRequiredField = 1,
    ValidationError = 2,
    ClassificationUncertain = 3,
    ManualReviewRequired = 4
}

public enum ReviewFailureKind
{
    /// <summary>Invalid workflow transition (409 state-conflict).</summary>
    InvalidTransition = 0,

    /// <summary>Lock not held or held by another user (423 review-locked).</summary>
    LockNotHeld = 1,

    /// <summary>Business validation failure (422 unprocessable-entity).</summary>
    Validation = 2,

    /// <summary>Caller may not perform the operation (403 forbidden).</summary>
    Forbidden = 3
}

/// <summary>Raised by the Review aggregate when a behaviour is not permitted; HTTP mapping is WP-S004R-03.</summary>
/// <summary>
/// A field that blocks approval. <paramref name="HasValue"/> distinguishes "no value" from "still needs review";
/// <paramref name="Required"/> is false for an optional field that is merely still flagged NeedsReview.
/// </summary>
public sealed record UnresolvedRequiredField(string FieldName, bool HasValue, bool Required = true);

/// <summary>A value that its field does not accept, with the text to show.</summary>
public sealed record InvalidFieldValue(string FieldName, string Message, string Code);

/// <summary>A schema rule that a review's final values break. <paramref name="Severity"/> is "error", "warning" or "info".</summary>
public sealed record ApprovalRuleIssue(string FieldName, string RuleId, string Code, string Severity, string Message);

/// <summary>A privileged reviewer's reason for approving despite error-severity rule violations.</summary>
public sealed record ApprovalOverride(string Reason);

public sealed class ReviewDomainException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewDomainException(ReviewFailureKind kind, string message, Guid? lockedBy = null, DateTime? lockExpiresAt = null, IReadOnlyList<UnresolvedRequiredField>? unresolvedFields = null,
        IReadOnlyList<ApprovalRuleIssue>? ruleIssues = null, string? lockReason = null, IReadOnlyList<InvalidFieldValue>? invalidFields = null)
        : base(message)
    {
        LockReason = lockReason;
        Kind = kind;
        LockedBy = lockedBy;
        LockExpiresAt = lockExpiresAt;
        UnresolvedFields = unresolvedFields ?? Array.Empty<UnresolvedRequiredField>();
        InvalidFields = invalidFields ?? Array.Empty<InvalidFieldValue>();
        RuleIssues = ruleIssues ?? Array.Empty<ApprovalRuleIssue>();
    }

    /// <summary>Per-field detail when approval is refused because required fields are unresolved (S-004R §2.5).</summary>
    public IReadOnlyList<UnresolvedRequiredField> UnresolvedFields { get; }

    /// <summary>Values that their fields do not accept, such as text in a number field; empty otherwise.</summary>
    public IReadOnlyList<InvalidFieldValue> InvalidFields { get; }

    /// <summary>Error-severity rule violations that refuse approval; empty otherwise.</summary>
    public IReadOnlyList<ApprovalRuleIssue> RuleIssues { get; }

    public ReviewFailureKind Kind { get; }

    public Guid? LockedBy { get; }

    /// <summary>One of <see cref="ReviewLockReasons"/> on a lock failure.</summary>
    public string? LockReason { get; }

    /// <summary>Display name of <see cref="LockedBy"/>, filled in by the application layer when it is known.</summary>
    public string? LockedByName { get; set; }

    public DateTime? LockExpiresAt { get; }
}
