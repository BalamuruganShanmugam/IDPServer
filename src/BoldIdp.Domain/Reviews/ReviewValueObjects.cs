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
    public ReviewDraftData(IReadOnlyDictionary<Guid, FieldChange> changes, string? notes)
    {
        Changes = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, FieldChange>(new Dictionary<Guid, FieldChange>(changes));
        Notes = notes;
    }

    public IReadOnlyDictionary<Guid, FieldChange> Changes { get; }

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

public sealed record ReviewLock(Guid LockedBy, DateTime AcquiredAt, DateTime ExpiresAt)
{
    public bool IsExpired(DateTime utcNow) => ExpiresAt <= utcNow;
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
