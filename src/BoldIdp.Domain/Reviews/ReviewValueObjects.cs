namespace BoldIdp.Domain.Reviews;

/// <summary>
/// A reviewer edit to one extraction field. LocationMetadata is the canonical bounding region
/// (existing extraction representation); no second bounding model exists (S-004R §1.2).
/// <see cref="Action"/> is the reviewer's intent on the way in; <see cref="State"/> is the explicit outcome the aggregate stamps and stores
/// (IDP-RV-002), so a stored change never has its state re-inferred from value equality. A null <see cref="FieldValue"/> is only valid with
/// <see cref="ReviewFieldAction.Validate"/>, where it means "keep the current value".
/// </summary>
public sealed record FieldChange(Guid FieldId, string? FieldValue, string? LocationMetadata = null, ReviewFieldAction? Action = null, FieldValidationStatus? State = null);

/// <summary>Saved partial progress (S-004R §2.3). Never alters the original extraction snapshot.</summary>
public sealed class ReviewDraftData
{
    public ReviewDraftData(IReadOnlyDictionary<Guid, FieldChange> changes, string? notes,
        IReadOnlyList<DocumentExtractionField>? added = null, IReadOnlyCollection<Guid>? deleted = null, IReadOnlyDictionary<Guid, string>? renames = null)
    {
        Added = added?.ToList() ?? [];
        Deleted = deleted?.ToHashSet() ?? [];
        Renames = new Dictionary<Guid, string>(renames ?? new Dictionary<Guid, string>());
        Changes = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, FieldChange>(new Dictionary<Guid, FieldChange>(changes));
        Notes = notes;
    }

    public IReadOnlyDictionary<Guid, FieldChange> Changes { get; }

    /// <summary>Cells the reviewer added (new table rows). They behave like extracted fields whose original value is empty.</summary>
    public IReadOnlyList<DocumentExtractionField> Added { get; }

    /// <summary>Ids of extracted or added cells the reviewer deleted (table rows removed).</summary>
    public IReadOnlyCollection<Guid> Deleted { get; }

    /// <summary>Explicit names ("Table.Column (n)") that pin a table cell to its row, so deleting a row never renumbers the others.</summary>
    public IReadOnlyDictionary<Guid, string> Renames { get; }

    public string? Notes { get; }
}

/// <summary>Final field set stored on approval, using the existing extraction field type (S-004R §2.5).</summary>
public sealed class ReviewApprovedData
{
    public ReviewApprovedData(IReadOnlyList<DocumentExtractionField> fields, string? notes)
    {
        _fields = fields.Select(Copy).ToList();
        Notes = notes;
    }

    private readonly List<DocumentExtractionField> _fields;

    /// <summary>Defensive copies; mutating them never changes the approved data.</summary>
    public IReadOnlyList<DocumentExtractionField> Fields => _fields.Select(Copy).ToList();

    private static DocumentExtractionField Copy(DocumentExtractionField f) => new()
    {
        Id = f.Id,
        ExtractionId = f.ExtractionId,
        FieldName = f.FieldName,
        FieldValue = f.FieldValue,
        Confidence = f.Confidence,
        PageNumber = f.PageNumber,
        Source = f.Source,
        ValidationStatus = f.ValidationStatus,
        LocationMetadata = f.LocationMetadata,
        ConfidenceSource = f.ConfidenceSource,
        CreatedAtUtc = f.CreatedAtUtc
    };

    public string? Notes { get; }
}

public sealed record ReviewLock(Guid LockedBy, DateTime AcquiredAt, DateTime ExpiresAt, Guid? SessionId = null, long Generation = 0, DateTime? LastActivityAt = null)
{
    public bool IsExpired(DateTime utcNow) => ExpiresAt <= utcNow;

    /// <summary>True when the user has been inactive for longer than <paramref name="timeout"/>. Locks without activity tracking never time out this way.</summary>
    public bool IsInactive(DateTime utcNow, TimeSpan timeout) => LastActivityAt is { } last && last + timeout <= utcNow;
}

/// <summary>The session a write request claims. <paramref name="Required"/> is true when the caller must prove a session (legacy calls disabled).</summary>
public sealed record ReviewSessionClaim(Guid? SessionId, long? Generation, bool Required = false);

/// <summary>Why a lock was refused or ended; sent to clients as the 423 <c>reason</c> member.</summary>
public static class ReviewLockReasons
{
    public const string HeldByOther = "held-by-other";
    public const string SessionExpired = "session-expired";
    public const string SessionReplaced = "session-replaced";
    public const string ReleasedByAdmin = "released-by-admin";
}

/// <summary>Workspace summary (S-004R §5).</summary>
public sealed record ReviewSummary(
    int TotalFields,
    int ValidatedFields,
    int NeedsReviewFields,
    int MissingFields,
    int ModifiedFields,
    int IssueCount,
    decimal OverallConfidence,
    int LowConfidenceFields = 0);

/// <summary>Table rows added and deleted in one save, worked out by the application layer from the schema (the domain knows no schema).</summary>
public sealed record ReviewRowEdits(IReadOnlyList<DocumentExtractionField> Added, IReadOnlyCollection<Guid> Deleted, IReadOnlyDictionary<Guid, string> Renames)
{
    public bool IsEmpty => Added.Count == 0 && Deleted.Count == 0 && Renames.Count == 0;
}
