using BoldIdp.Domain;

namespace BoldIdp.Domain.Reviews;

/// <summary>
/// Review aggregate root (S-004R §3.1). Owns workflow state, lock, draft and approved data.
/// Extraction fields reuse <see cref="DocumentExtractionField"/>; no separate field contract exists.
/// Time is passed in by callers (UTC) so behaviour is deterministic.
/// </summary>
public sealed class Review
{
    private const string ReviewerSource = "Reviewer";

    /// <summary>The source of a value that AI filled in. Such a value needs review until a person confirms, corrects or clears it.</summary>
    public const string AiSource = "AI";

    // Not readonly: the database layer sets these when it loads a review.
    private List<DocumentExtractionField> _originalFields;
    private List<ReviewReason> _reasons;
    private readonly List<ReviewDomainEvent> _events = new();

    /// <summary>For the database layer only: EF Core fills every column after creating the object. Not for application code.</summary>
    private Review()
    {
        DocumentName = string.Empty;
        DocumentType = string.Empty;
        RowVersion = Array.Empty<byte>();
        _originalFields = new List<DocumentExtractionField>();
        _reasons = new List<ReviewReason>();
    }

    private Review(
        Guid id,
        Guid tenantId,
        Guid documentId,
        Guid extractionId,
        string documentName,
        string documentType,
        string? schemaName,
        string? schemaVersion,
        ReviewReason primaryReason,
        List<ReviewReason> reasons,
        List<DocumentExtractionField> originalFields,
        DateTime now)
    {
        Id = id;
        TenantId = tenantId;
        DocumentId = documentId;
        ExtractionId = extractionId;
        DocumentName = documentName;
        DocumentType = documentType;
        SchemaName = schemaName;
        SchemaVersion = schemaVersion;
        ReviewStatus = ReviewStatus.NeedsReview;
        ReviewReason = primaryReason;
        _reasons = reasons;
        _originalFields = originalFields;
        CreatedAt = now;
        UpdatedAt = now;
        RowVersion = Array.Empty<byte>();
        RefreshSummary();
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid ExtractionId { get; private set; }
    public string DocumentName { get; private set; }
    public string DocumentType { get; private set; }

    public ReviewStatus ReviewStatus { get; private set; }
    public ReviewReason ReviewReason { get; private set; }
    public IReadOnlyList<ReviewReason> Reasons => _reasons;

    public int IssueCount { get; private set; }
    public decimal OverallConfidence { get; private set; }

    /// <summary>Defensive copies; mutating them never changes the snapshot.</summary>
    public IReadOnlyList<DocumentExtractionField> OriginalFields => _originalFields.Select(Clone).ToList();
    public ReviewDraftData? DraftData { get; private set; }
    public ReviewApprovedData? ApprovedData { get; private set; }

    public Guid? AssignedTo { get; private set; }
    public DateTime? AssignedAt { get; private set; }
    public ReviewLock? Lock { get; private set; }

    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public string? RejectionReason { get; private set; }

    // Per-outcome audit: approval and rejection each keep their own actor, time and comments (Notes and CompletedBy stay for compatibility).
    public Guid? ApprovedBy { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public string? ApprovalComments { get; private set; }
    public Guid? RejectedBy { get; private set; }
    public DateTime? RejectedAt { get; private set; }
    public string? RejectionComments { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>Opaque concurrency token, maintained by persistence (WP-S004R-02).</summary>
    public byte[] RowVersion { get; private set; }

    public IReadOnlyList<ReviewDomainEvent> DomainEvents => _events;

    public void ClearDomainEvents() => _events.Clear();

    /// <summary>Removes one event after it has been durably handled, so a partially failed drain never repeats it (D-S004R-08-03).</summary>
    public void AcknowledgeDomainEvent(ReviewDomainEvent domainEvent) => _events.Remove(domainEvent);

    public bool IsTerminal => ReviewStatus is ReviewStatus.Approved or ReviewStatus.Rejected or ReviewStatus.Superseded;

    public string? SchemaName { get; private set; }
    public string? SchemaVersion { get; private set; }

    public void UpdateSnapshot(string documentType, string? schemaName, string? schemaVersion)
    {
        DocumentType = documentType;
        SchemaName = schemaName;
        SchemaVersion = schemaVersion;
    }


    /// <summary>Primary reason precedence (S-004R §1.4 rule 2); ManualReviewRequired is primary only when sole.</summary>
    private static readonly ReviewReason[] Precedence =
    {
        ReviewReason.ClassificationUncertain,
        ReviewReason.MissingRequiredField,
        ReviewReason.ValidationError,
        ReviewReason.LowConfidence,
        ReviewReason.ManualReviewRequired
    };

    /// <summary>Creates a review in NeedsReview with an immutable snapshot of the extraction fields.</summary>
    public static Review Create(
        Guid tenantId,
        Guid documentId,
        Guid extractionId,
        string documentName,
        string documentType,
        IEnumerable<ReviewReason> reasons,
        IEnumerable<DocumentExtractionField> extractionFields,
        DateTime now,
        Guid? id = null)
        => Create(tenantId, documentId, extractionId, documentName, documentType, null, null, reasons, extractionFields, now, id);

    public static Review Create(
        Guid tenantId,
        Guid documentId,
        Guid extractionId,
        string documentName,
        string documentType,
        string? schemaName,
        string? schemaVersion,
        IEnumerable<ReviewReason> reasons,
        IEnumerable<DocumentExtractionField> extractionFields,
        DateTime now,
        Guid? id = null,
        ReviewFieldScope? scope = null)
    {
        var distinct = reasons.Distinct().ToList();
        if (distinct.Count == 0)
        {
            throw new ReviewDomainException(ReviewFailureKind.Validation, "A review requires at least one review reason.");
        }

        var primary = Precedence.First(distinct.Contains);
        var ordered = Precedence.Where(distinct.Contains).ToList();
        var snapshot = extractionFields.Select(CloneNormalized).ToList();

        var review = new Review(id ?? Guid.NewGuid(), tenantId, documentId, extractionId, documentName, documentType, schemaName, schemaVersion, primary, ordered, snapshot, now);
        // FR-7D.4: the stored counts (queue issue count and confidence) cover only the fields the reviewer sees.
        if (scope is not null) review.RefreshSummary(scope);
        review.Raise(new ReviewCreated(review.Id, tenantId, documentId, extractionId, primary, ordered, review.GetSummary(), now));
        return review;
    }

    /// <summary>Effective field set: extracted values overlaid with draft (or approved) values (S-004R §2.2, §5.1).</summary>
    public IReadOnlyList<DocumentExtractionField> GetEffectiveFields()
    {
        if (ApprovedData is not null)
        {
            return ApprovedData.Fields;
        }

        return BuildEffective(DraftData?.Changes, approving: false);
    }

    /// <summary>The fields as they would be approved if these unsaved changes were applied on top of the draft. Changes nothing.</summary>
    public IReadOnlyList<DocumentExtractionField> PreviewEffectiveFields(IEnumerable<FieldChange>? changes)
    {
        var merged = new Dictionary<Guid, FieldChange>(DraftData?.Changes ?? new Dictionary<Guid, FieldChange>());
        var originals = _originalFields.ToDictionary(f => f.Id);
        foreach (var change in changes ?? Array.Empty<FieldChange>())
        {
            if (!originals.TryGetValue(change.FieldId, out var original)) continue;
            merged.TryGetValue(change.FieldId, out var existing);
            merged[change.FieldId] = Resolve(change, original, existing);
        }

        return BuildEffective(merged, approving: true);
    }

    public ReviewSummary GetSummary() => ReviewSummaryCalculator.Calculate(GetEffectiveFields());

    /// <summary>NeedsReview -> InReview (S-004R §6.3). Assigns the caller when unassigned.</summary>
    public void Start(Guid reviewerId, DateTime now)
    {
        if (ReviewStatus != ReviewStatus.NeedsReview)
        {
            throw Conflict($"Cannot start a review with status '{ReviewStatus}'.");
        }

        ReviewStatus = ReviewStatus.InReview;
        StartedAt = now;
        UpdatedAt = now;
        // Opening a review no longer makes the opener its permanent assignee: assignment is explicit (Assign / Reassign) so another processor can take over after expiry.
        Raise(new ReviewStarted(Id, TenantId, reviewerId, now));
    }

    /// <summary>
    /// Acquires or renews the lock (S-004R §4). Starts the review when NeedsReview.
    /// A non-assignee may lock only when the review is unassigned or <paramref name="canManage"/> is true (§4.4).
    /// </summary>
    public void AcquireLock(Guid reviewerId, TimeSpan duration, DateTime now, bool canManage = false, Guid? sessionId = null, long? generation = null, TimeSpan? inactivityTimeout = null, bool allowLegacyRenewal = true)
    {
        EnsureNotTerminal();
        var timeout = inactivityTimeout ?? DefaultInactivityTimeout;

        if (Lock is { } current && !current.IsExpired(now) && !current.IsInactive(now, timeout))
        {
            // Renewal: the caller proves the session it already holds. A lock without a session (granted before sessions existed) is renewed by its own user.
            var sameSession = sessionId is not null && current.SessionId == sessionId && (generation is null || generation == current.Generation);
            var legacyRenewal = sessionId is null && current.LockedBy == reviewerId && (allowLegacyRenewal || current.SessionId is null);
            if (!sameSession && !legacyRenewal)
            {
                var reason = sessionId is not null && generation < current.Generation ? ReviewLockReasons.SessionReplaced : ReviewLockReasons.HeldByOther;
                throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "This review is being edited by another user.", current.LockedBy, current.ExpiresAt, lockReason: reason);
            }

            if (sameSession && current.LockedBy != reviewerId)
            {
                throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "This review is being edited by another user.", current.LockedBy, current.ExpiresAt, lockReason: ReviewLockReasons.HeldByOther);
            }

            Lock = current with { ExpiresAt = now.Add(duration), LastActivityAt = current.LastActivityAt ?? now };
            UpdatedAt = now;
            Raise(new ReviewLocked(Id, TenantId, reviewerId, Lock.ExpiresAt, true, now) { SessionId = Lock.SessionId, Generation = Lock.Generation });
            return;
        }

        if (AssignedTo is { } assignee && assignee != reviewerId && !canManage)
        {
            throw new ReviewDomainException(ReviewFailureKind.Forbidden, "The review is assigned to another reviewer.");
        }

        // A lock that ran out (lease or inactivity) is released first: the review goes back to Needs Review, then this grant takes it again.
        var previous = Lock;
        ReleaseExpiredLock(reviewerId, now, timeout);

        if (ReviewStatus == ReviewStatus.NeedsReview)
        {
            Start(reviewerId, now);
        }

        LockGeneration++;
        LastReleaseReason = null;
        Lock = new ReviewLock(reviewerId, now, now.Add(duration), Guid.NewGuid(), LockGeneration, now);
        UpdatedAt = now;
        Raise(new ReviewLocked(Id, TenantId, reviewerId, Lock.ExpiresAt, false, now)
        {
            SessionId = Lock.SessionId,
            Generation = Lock.Generation,
            TakenOverFrom = previous?.LockedBy,
            PreviousGeneration = previous?.Generation
        });
    }

    /// <summary>Lease and inactivity defaults (Phase 1); the application layer passes the configured values.</summary>
    public static readonly TimeSpan DefaultInactivityTimeout = TimeSpan.FromMinutes(20);

    /// <summary>Per-review counter, +1 on every successful lock grant, never on heartbeat. Lets a late write from an older session be recognised.</summary>
    public long LockGeneration { get; private set; }

    /// <summary>Why the last lock ended (exit, logout, pageClose, admin, expired, inactivity); null while locked or never locked.</summary>
    public string? LastReleaseReason { get; private set; }

    /// <summary>
    /// Keeps the lease alive (Phase 1 heartbeat). Changes no status and no rowVersion. Only a heartbeat that reports user activity resets the inactivity clock.
    /// </summary>
    public ReviewLock Heartbeat(Guid userId, ReviewSessionClaim claim, bool userActive, TimeSpan lease, DateTime now, TimeSpan? inactivityTimeout = null)
    {
        EnsureNotTerminal();
        RequireSession(userId, claim, now, inactivityTimeout ?? DefaultInactivityTimeout);
        Lock = Lock! with { ExpiresAt = now.Add(lease), LastActivityAt = userActive ? now : Lock!.LastActivityAt };
        return Lock;
    }

    /// <summary>
    /// Releases the lock and returns an In Review review to Needs Review. Idempotent when none exists, or when <paramref name="sessionId"/> is
    /// not the current session (unless forced). Saved draft and manager assignment are kept.
    /// </summary>
    public void ReleaseLock(Guid userId, bool force, DateTime now, Guid? sessionId = null, string? reason = null, TimeSpan? inactivityTimeout = null)
    {
        if (Lock is null)
        {
            return;
        }

        var current = Lock;
        if (ReleaseExpiredLock(userId, now, inactivityTimeout ?? DefaultInactivityTimeout))
        {
            return;
        }

        if (sessionId is not null && current.SessionId != sessionId && !force)
        {
            return;
        }

        if (current.LockedBy != userId && !force)
        {
            throw new ReviewDomainException(ReviewFailureKind.Forbidden, "Only the lock owner or a user with force-unlock permission may release the lock.");
        }

        EndLock(userId, current, forced: current.LockedBy != userId, expired: false, reason ?? (current.LockedBy != userId ? "admin" : "exit"), now);
    }

    /// <summary>
    /// Releases the lock when its lease ended or its holder was inactive too long. Used by every lock path and by the cleanup job.
    /// Returns true when a lock was released.
    /// </summary>
    public bool ReleaseExpiredLock(Guid actor, DateTime now, TimeSpan? inactivityTimeout = null)
    {
        if (Lock is not { } current)
        {
            return false;
        }

        var inactive = current.IsInactive(now, inactivityTimeout ?? DefaultInactivityTimeout);
        if (!current.IsExpired(now) && !inactive)
        {
            return false;
        }

        EndLock(actor, current, forced: false, expired: true, inactive ? "inactivity" : "expired", now);
        return true;
    }

    private void EndLock(Guid actor, ReviewLock current, bool forced, bool expired, string reason, DateTime now)
    {
        Lock = null;
        LastReleaseReason = reason;
        if (ReviewStatus == ReviewStatus.InReview)
        {
            ReviewStatus = ReviewStatus.NeedsReview;
        }

        UpdatedAt = now;
        Raise(new ReviewUnlocked(Id, TenantId, actor, current.LockedBy, forced, expired, now) { Reason = reason });
    }

    /// <summary>Persists partial progress (S-004R §2.3). Requires an unexpired lock owned by the caller; extends it.</summary>
    public void SaveDraft(Guid reviewerId, IEnumerable<FieldChange> changes, string? notes, TimeSpan lockDuration, DateTime now, bool canManage = false,
        ReviewFieldScope? scope = null, ReviewRowEdits? rows = null, ReviewSessionClaim? session = null)
    {
        EnsureCanWrite(reviewerId, now, requireInReview: false, "save a draft", canManage, session);

        var incoming = changes.ToList();
        // Validate before any mutation so a rejected save never leaves a half-started review behind.
        var known = BaseFields().Select(f => f.Id).ToHashSet();
        foreach (var change in incoming)
        {
            if (!known.Contains(change.FieldId))
            {
                throw new ReviewDomainException(ReviewFailureKind.Validation, $"Unknown fieldId '{change.FieldId}'.");
            }
        }

        if (ReviewStatus == ReviewStatus.NeedsReview)
        {
            Start(reviewerId, now);
        }

        var notesBefore = DraftData?.Notes;
        var effectiveBefore = BuildEffective(DraftData?.Changes, approving: false).ToDictionary(f => f.Id);
        var merged = new Dictionary<Guid, FieldChange>(DraftData?.Changes ?? new Dictionary<Guid, FieldChange>());
        var originals = BaseFields().ToDictionary(f => f.Id);

        foreach (var change in incoming)
        {
            if (!originals.TryGetValue(change.FieldId, out var original))
            {
                throw new ReviewDomainException(ReviewFailureKind.Validation, $"Unknown fieldId '{change.FieldId}'.");
            }

            merged.TryGetValue(change.FieldId, out var existing);
            var resolved = Resolve(change, original, existing);
            var sameAsOriginal = string.Equals(resolved.FieldValue, original.FieldValue ?? string.Empty, StringComparison.Ordinal);
            var currentlyModified = existing is not null
                && !string.Equals(existing.FieldValue ?? string.Empty, original.FieldValue ?? string.Empty, StringComparison.Ordinal);

            // Legacy changes (no explicit action): the original value reverts a modified field; otherwise it is a reviewer confirmation (§2.3, §5.1).
            // An explicit Validate or Correct never reverts: its stored state is what the reviewer chose (IDP-RV-002).
            if (change.Action is null && sameAsOriginal && currentlyModified)
            {
                merged.Remove(change.FieldId);
            }
            else
            {
                merged[change.FieldId] = resolved;
            }
        }

        var added = (DraftData?.Added ?? []).ToList();
        var deleted = (DraftData?.Deleted ?? []).ToHashSet();
        var renames = new Dictionary<Guid, string>(DraftData?.Renames ?? new Dictionary<Guid, string>());
        if (rows is not null)
        {
            added.AddRange(rows.Added);
            foreach (var id in rows.Deleted)
            {
                // A cell the reviewer added is simply dropped; an extracted one is remembered as deleted. Either way its edits go with it.
                if (added.RemoveAll(a => a.Id == id) == 0) deleted.Add(id);
                merged.Remove(id);
                renames.Remove(id);
            }

            foreach (var (id, name) in rows.Renames) renames[id] = name;
        }

        DraftData = new ReviewDraftData(merged, notes, added, deleted, renames);
        Notes = notes;
        RefreshSummary(scope);

        var effectiveAfter = GetEffectiveFields().ToDictionary(f => f.Id);
        foreach (var id in incoming.Select(c => c.FieldId).Distinct())
        {
            if (effectiveBefore.TryGetValue(id, out var before) && effectiveAfter.TryGetValue(id, out var after)) RaiseFieldEvents(reviewerId, before, after, now);
        }

        Lock = Lock! with { ExpiresAt = now.Add(lockDuration), LastActivityAt = now };
        UpdatedAt = now;
        Raise(new ReviewDraftSaved(Id, TenantId, reviewerId, incoming.Count, notesBefore, notes, GetSummary(), now));
    }

    /// <summary>
    /// InReview -> Approved (S-004R §2.5, §1.5). <paramref name="requiredFieldNames"/> is supplied by the
    /// extraction schema service, which owns required-field determination; the review module does not define it.
    /// </summary>
    /// <param name="scope">
    /// The review's fields as its schema sees them (FR-7D.3, FR-7D.4): only visible fields block while NeedsReview, required ones
    /// block while unresolved, and the stored summary covers visible fields only. Null: name-based required fields and every field
    /// in scope (behaviour before FR-7D.3).
    /// </param>
    public void Approve(Guid reviewerId, IEnumerable<FieldChange>? changes, string? notes, IReadOnlyCollection<string> requiredFieldNames, DateTime now, bool canManage = false,
        ReviewFieldScope? scope = null, Func<IReadOnlyList<DocumentExtractionField>, IReadOnlyList<ApprovalRuleIssue>>? ruleCheck = null,
        ApprovalOverride? approvalOverride = null, ReviewSessionClaim? session = null)
    {
        EnsureCanWrite(reviewerId, now, requireInReview: true, "approve", canManage, session);

        var merged = new Dictionary<Guid, FieldChange>(DraftData?.Changes ?? new Dictionary<Guid, FieldChange>());
        var originals = BaseFields().ToDictionary(f => f.Id);
        var effectiveBefore = BuildEffective(merged, approving: false).ToDictionary(f => f.Id);

        foreach (var change in changes ?? Array.Empty<FieldChange>())
        {
            if (!originals.ContainsKey(change.FieldId))
            {
                throw new ReviewDomainException(ReviewFailureKind.Validation, $"Unknown fieldId '{change.FieldId}'.");
            }

            merged.TryGetValue(change.FieldId, out var existing);
            merged[change.FieldId] = Resolve(change, originals[change.FieldId], existing);
        }

        var unresolved = FindUnresolvedRequiredFields(merged, requiredFieldNames, scope);
        if (unresolved.Count > 0)
        {
            throw new ReviewDomainException(
                ReviewFailureKind.Validation,
                "Review cannot be approved while required fields are unresolved.",
                unresolvedFields: unresolved.Select(f => ToBlocker(f, requiredFieldNames, scope)).ToList());
        }

        var approved = BuildEffective(merged, approving: true);
        // Rule check on the values that would be approved. Errors refuse approval unless a permitted reviewer overrides with a reason; warnings never block.
        var blockingIssues = (ruleCheck?.Invoke(approved) ?? Array.Empty<ApprovalRuleIssue>())
            .Where(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase)).ToList();
        if (blockingIssues.Count > 0 && approvalOverride is null)
        {
            throw new ReviewDomainException(ReviewFailureKind.Validation, "Review cannot be approved while validation rules fail.", ruleIssues: blockingIssues);
        }

        DraftData = merged.Count > 0 || DraftData is not null ? new ReviewDraftData(merged, notes ?? DraftData?.Notes, DraftData?.Added, DraftData?.Deleted, DraftData?.Renames) : null;
        ApprovedData = new ReviewApprovedData(approved, notes ?? DraftData?.Notes);

        foreach (var field in approved)
        {
            RaiseFieldEvents(reviewerId, effectiveBefore[field.Id], field, now);
        }

        ReviewStatus = ReviewStatus.Approved;
        CompletedAt = now;
        CompletedBy = reviewerId;
        ApprovedBy = reviewerId;
        ApprovedAt = now;
        ApprovalComments = notes ?? DraftData?.Notes;
        Notes = notes ?? Notes;
        Lock = null;
        UpdatedAt = now;
        var approvedSummary = ReviewSummaryCalculator.Calculate(scope is null ? approved : approved.Where(f => scope.Visible.Contains(f.Id)).ToList());
        IssueCount = approvedSummary.IssueCount;
        OverallConfidence = approvedSummary.OverallConfidence;
        // The override is raised first so it is audited before ReviewCompleted is published to the export step, which reads it.
        if (blockingIssues.Count > 0 && approvalOverride is not null)
        {
            Raise(new ReviewApprovalOverridden(Id, TenantId, reviewerId, approvalOverride.Reason, blockingIssues, now));
        }

        Raise(new ReviewCompleted(Id, TenantId, reviewerId, DocumentId, now));
        Raise(new ReviewApproved(Id, TenantId, reviewerId, approvedSummary, ApprovedData.Notes, now));
    }

    /// <summary>
    /// Turns a request change into the change that is stored, with its explicit state (IDP-RV-002).
    /// Validate keeps the current value and never changes it; Correct needs a value; no action keeps the legacy value-comparison rule.
    /// </summary>
    private static FieldChange Resolve(FieldChange change, DocumentExtractionField original, FieldChange? existing)
    {
        var originalValue = original.FieldValue ?? string.Empty;
        var currentValue = existing?.FieldValue ?? originalValue;

        switch (change.Action)
        {
            case ReviewFieldAction.Validate:
                if (change.FieldValue is not null && !string.Equals(change.FieldValue, currentValue, StringComparison.Ordinal))
                {
                    throw new ReviewDomainException(ReviewFailureKind.Validation, $"Field '{original.FieldName}' cannot be validated with a different value; use the Correct action to change it.");
                }

                if (string.IsNullOrEmpty(currentValue))
                {
                    throw new ReviewDomainException(ReviewFailureKind.Validation, $"Field '{original.FieldName}' has no value and cannot be validated; correct it first.");
                }

                // Confirming an already corrected value keeps it Corrected, so a later confirm can never undo the correction.
                var corrected = !string.Equals(currentValue, originalValue, StringComparison.Ordinal);
                return change with { FieldValue = currentValue, State = corrected ? FieldValidationStatus.Modified : FieldValidationStatus.Validated };

            case ReviewFieldAction.Correct:
                if (change.FieldValue is null)
                {
                    throw new ReviewDomainException(ReviewFailureKind.Validation, $"Field '{original.FieldName}' needs a value to be corrected.");
                }

                return change with { State = change.FieldValue.Length == 0 ? FieldValidationStatus.Missing : FieldValidationStatus.Modified };

            default:
                // IDP-RV-004: a missing value is never turned into an empty one. Confirming a field is the Validate action; clearing it sends an empty string.
                if (change.FieldValue is null)
                {
                    throw new ReviewDomainException(ReviewFailureKind.Validation, $"Field '{original.FieldName}' needs a fieldValue. To confirm it without a value use action Validate; to clear it send an empty string.");
                }

                var same = string.Equals(change.FieldValue, originalValue, StringComparison.Ordinal);
                return change with { State = same ? FieldValidationStatus.Validated : FieldValidationStatus.Modified };
        }
    }

    /// <summary>
    /// What stops this review from being approved, judged only on the persisted draft state (IDP-RV-003). Approval and the workspace
    /// both use this, so what a reviewer sees as "remaining" is exactly what approval enforces.
    /// </summary>
    public IReadOnlyList<UnresolvedRequiredField> GetApprovalBlockers(IReadOnlyCollection<string> requiredFieldNames, ReviewFieldScope? scope = null) =>
        FindUnresolvedRequiredFields(DraftData?.Changes ?? new Dictionary<Guid, FieldChange>(), requiredFieldNames, scope)
            .Select(f => ToBlocker(f, requiredFieldNames, scope))
            .ToList();

    private static UnresolvedRequiredField ToBlocker(DocumentExtractionField f, IReadOnlyCollection<string> required, ReviewFieldScope? scope) =>
        new(f.FieldName, !string.IsNullOrEmpty(f.FieldValue),
            required.Contains(f.FieldName, StringComparer.OrdinalIgnoreCase)
            || (scope is not null && (scope.Required.Contains(f.Id) || scope.MissingRequired.Contains(f.FieldName, StringComparer.OrdinalIgnoreCase))));

    private IReadOnlyList<DocumentExtractionField> FindUnresolvedRequiredFields(IReadOnlyDictionary<Guid, FieldChange> merged, IReadOnlyCollection<string> requiredFieldNames,
        ReviewFieldScope? scope = null)
    {
        var required = new HashSet<string>(requiredFieldNames, StringComparer.OrdinalIgnoreCase);
        var effective = BuildEffective(merged, approving: false);
        // S-004R §1.5: approval eligibility evaluates required fields only.
        var unresolved = effective.Where(f => required.Contains(f.FieldName)
            && (string.IsNullOrEmpty(f.FieldValue)
                || ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) is FieldValidationStatus.NeedsReview or FieldValidationStatus.Missing)).ToList();

        // S-004R §1.10/§1.11: a required field the schema now demands but the review does not hold is Missing (schema changed after creation).
        var present = new HashSet<string>(effective.Select(f => f.FieldName), StringComparer.OrdinalIgnoreCase);
        unresolved.AddRange(required.Where(n => !present.Contains(n))
            .Select(n => new DocumentExtractionField { FieldName = n, ValidationStatus = nameof(FieldValidationStatus.Missing) }));

        // A field still flagged NeedsReview has not been validated or corrected by a human, so it blocks approval even when optional.
        if (scope is not null)
        {
            // FR-7D.4: schema-required fields matched by id (table cells included), then required schema fields never extracted.
            unresolved.AddRange(effective.Where(f => scope.Required.Contains(f.Id)
                && (string.IsNullOrEmpty(f.FieldValue)
                    || ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) is FieldValidationStatus.NeedsReview or FieldValidationStatus.Missing)
                && unresolved.All(u => u.Id != f.Id)));
            unresolved.AddRange(scope.MissingRequired
                .Where(n => unresolved.All(u => !string.Equals(u.FieldName, n, StringComparison.OrdinalIgnoreCase)))
                .Select(n => new DocumentExtractionField { FieldName = n, ValidationStatus = nameof(FieldValidationStatus.Missing) }));
        }

        // Only fields the reviewer can see count (FR-7D.3); required fields above always count.
        unresolved.AddRange(effective.Where(f => ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) == FieldValidationStatus.NeedsReview
            && (scope is null || scope.Visible.Contains(f.Id))
            && unresolved.All(u => u.Id != f.Id)));
        return unresolved;
    }

    /// <summary>
    /// Ordered preconditions of draft/approve/reject (S-004R §4.3, §4.4): state (409), then assignment ownership (403),
    /// then lock ownership (423). Assignment is evaluated before the lock check; <paramref name="canManage"/> bypasses it.
    /// </summary>
    public void EnsureCanWrite(Guid userId, DateTime now, bool requireInReview, string action, bool canManage = false, ReviewSessionClaim? session = null)
    {
        if (requireInReview)
        {
            RequireInReview(action);
        }
        else
        {
            EnsureNotTerminal();
        }

        if (AssignedTo is { } assignee && assignee != userId && !canManage)
        {
            throw new ReviewDomainException(ReviewFailureKind.Forbidden, "The review is assigned to another reviewer.");
        }

        if (session is not null && (session.SessionId is not null || session.Required))
        {
            RequireSession(userId, session, now, DefaultInactivityTimeout);
        }
        else
        {
            RequireLockOwner(userId, now);
        }
    }

    /// <summary>InReview -> Rejected (S-004R §2.6). Draft is retained for audit; lock released.</summary>
    public void Reject(Guid reviewerId, string reason, string? notes, DateTime now, bool canManage = false, ReviewSessionClaim? session = null)
    {
        EnsureCanWrite(reviewerId, now, requireInReview: true, "reject", canManage, session);

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 100)
        {
            throw new ReviewDomainException(ReviewFailureKind.Validation, "Reject reason is required (max 100 characters).");
        }

        // Comments are optional (the reject dialog asks only for a reason); when given they are kept for the audit.
        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (notes is { Length: > 2000 })
        {
            throw new ReviewDomainException(ReviewFailureKind.Validation, "Reject notes must be at most 2000 characters.");
        }

        ReviewStatus = ReviewStatus.Rejected;
        RejectionReason = reason;
        Notes = notes;
        RejectedBy = reviewerId;
        RejectedAt = now;
        RejectionComments = notes;
        CompletedAt = now;
        CompletedBy = reviewerId;
        Lock = null;
        UpdatedAt = now;
        Raise(new ReviewRejected(Id, TenantId, reviewerId, reason, notes ?? string.Empty, now));
    }

    /// <summary>The reason recorded when a schema change sends a document back for processing.</summary>
    public const string SchemaChangedReason = "Schema changed";

    /// <summary>
    /// NeedsReview/InReview -> Superseded, done by the system when the document's schema changed: the document is processed again
    /// against the new schema and gets a fresh review. Not a rejection. Works whoever holds the lock; the draft is kept for audit.
    /// </summary>
    public void CloseForSchemaChange(string notes, DateTime now) => Supersede(SchemaChangedReason, notes, now);

    /// <summary>The reason recorded when a person picked another schema for the document.</summary>
    public const string SchemaPickedReason = "Another schema was picked";

    /// <summary>
    /// NeedsReview/InReview -> Superseded, when a person picked another schema: the saved text is matched to it and the document gets a
    /// fresh review. Not a rejection. The draft is kept for audit.
    /// </summary>
    public void CloseForSchemaPick(string notes, DateTime now) => Supersede(SchemaPickedReason, notes, now);

    /// <summary>The reason recorded when a user reprocesses the document: classified again from the saved extraction (no OCR).</summary>
    public const string ManualReprocessReason = "Reprocessed manually";

    /// <summary>The reason recorded when a user reprocesses the document with OCR and extraction run again.</summary>
    public const string ManualReextractReason = "Re-extracted manually";

    /// <summary>
    /// NeedsReview/InReview -> Superseded, when a user reprocesses the document (for example after adding or deleting a schema, so it is
    /// classified against the current schemas). Not a rejection; the document gets a fresh review. The draft is kept for audit.
    /// </summary>
    public void CloseForReprocess(bool reextract, string notes, DateTime now) =>
        Supersede(reextract ? ManualReextractReason : ManualReprocessReason, notes, now);

    private void Supersede(string reason, string notes, DateTime now)
    {
        EnsureNotTerminal();
        var before = ReviewStatus;
        ReviewStatus = ReviewStatus.Superseded;
        Notes = notes;
        CompletedAt = now;
        Lock = null;
        UpdatedAt = now;
        Raise(new ReviewSuperseded(Id, TenantId, before, reason, notes, now));
    }

    /// <summary>Assigns an unassigned review in NeedsReview/InReview; never changes state (S-004R §2.7).</summary>
    public void Assign(Guid reviewerId, Guid assignedBy, DateTime now, string? notes = null)
    {
        EnsureNotTerminal();
        if (AssignedTo is not null)
        {
            throw Conflict("The review is already assigned; use reassign.");
        }

        AssignedTo = reviewerId;
        AssignedAt = now;
        UpdatedAt = now;
        Raise(new ReviewAssigned(Id, TenantId, assignedBy, reviewerId, now, notes));
    }

    /// <summary>
    /// Reassigns an assigned review. With an active lock, <paramref name="canManage"/> is required and the lock
    /// is force-released (ReviewUnlocked forced=true); the draft is kept (S-004R §2.7).
    /// </summary>
    public void Reassign(Guid toReviewerId, string reason, Guid reassignedBy, bool canManage, DateTime now, string? notes = null)
    {
        EnsureNotTerminal();
        if (AssignedTo is null)
        {
            throw Conflict("The review is not assigned; use assign.");
        }

        if (AssignedTo == toReviewerId)
        {
            throw Conflict("The review is already assigned to that reviewer.");
        }

        CleanUpExpiredLock(reassignedBy, now);
        if (Lock is { } current)
        {
            if (!canManage)
            {
                throw new ReviewDomainException(ReviewFailureKind.Forbidden, "Reassigning a review with an active lock requires manage permission.");
            }

            EndLock(reassignedBy, current, forced: true, expired: false, "admin", now);
        }

        var previous = AssignedTo;
        AssignedTo = toReviewerId;
        AssignedAt = now;
        UpdatedAt = now;
        Raise(new ReviewReassigned(Id, TenantId, reassignedBy, previous, toReviewerId, reason, now, notes));
    }

    // ---- helpers ----

    /// <summary>
    /// Legacy <see cref="FieldModified"/> is raised exactly as before (value or status changed). Reviewer intent is added beside it:
    /// <see cref="FieldCorrected"/> when the value changed, <see cref="FieldValidated"/> when the value is kept and the reviewer confirmed it
    /// (status moved, or an already-valid field was taken over by the reviewer).
    /// </summary>
    private void RaiseFieldEvents(Guid reviewerId, DocumentExtractionField before, DocumentExtractionField after, DateTime now)
    {
        var valueChanged = !string.Equals(before.FieldValue, after.FieldValue, StringComparison.Ordinal);
        var statusChanged = before.ValidationStatus != after.ValidationStatus;
        var confirmedByReviewer = !valueChanged && before.Source != after.Source && after.Source == ReviewerSource;
        if (!valueChanged && !statusChanged && !confirmedByReviewer)
        {
            return;
        }

        if (valueChanged || statusChanged)
        {
            Raise(new FieldModified(Id, TenantId, reviewerId, after.Id, after.FieldName, before.FieldValue, after.FieldValue, before.ValidationStatus, after.ValidationStatus, before.LocationMetadata, after.LocationMetadata, now));
        }

        if (valueChanged)
        {
            Raise(new FieldCorrected(Id, TenantId, reviewerId, after.Id, after.FieldName, before.FieldValue, after.FieldValue, before.ValidationStatus, after.ValidationStatus, before.LocationMetadata, after.LocationMetadata, now));
        }
        else
        {
            Raise(new FieldValidated(Id, TenantId, reviewerId, after.Id, after.FieldName, before.FieldValue, after.FieldValue, before.ValidationStatus, after.ValidationStatus, before.LocationMetadata, after.LocationMetadata, now));
        }
    }

    /// <summary>Recounts the stored issue count and confidence over the fields in <paramref name="scope"/> (all fields when null).</summary>
    public void RefreshSummary(ReviewFieldScope? scope = null)
    {
        var effective = GetEffectiveFields();
        var summary = ReviewSummaryCalculator.Calculate(scope is null ? effective : effective.Where(f => scope.Visible.Contains(f.Id)).ToList());
        IssueCount = summary.IssueCount;
        OverallConfidence = summary.OverallConfidence;
    }

    /// <summary>Removes an expired lock and records it as an expired unlock (S-004R §8).</summary>
    private void CleanUpExpiredLock(Guid actor, DateTime now) => ReleaseExpiredLock(actor, now);

    private long _version;

    /// <summary>Every raised event is a successful mutation; rowVersion changes with it (S-004R §4.1.1).</summary>
    private void Raise(ReviewDomainEvent e)
    {
        _events.Add(e);
        RowVersion = BitConverter.GetBytes(++_version);
    }

    private static ReviewDomainException Conflict(string message) => new(ReviewFailureKind.InvalidTransition, message);

    private void EnsureNotTerminal()
    {
        if (IsTerminal)
        {
            throw Conflict($"Review is {ReviewStatus} and can no longer be changed.");
        }
    }

    private void RequireInReview(string action)
    {
        if (ReviewStatus != ReviewStatus.InReview)
        {
            throw Conflict($"Cannot {action} a review with status '{ReviewStatus}'.");
        }
    }

    private void RequireLockOwner(Guid userId, DateTime now)
    {
        if (Lock is null || Lock.IsExpired(now))
        {
            throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "The caller does not hold an unexpired lock on this review.", lockReason: NoLockReason(null));
        }

        if (Lock.LockedBy != userId)
        {
            throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "This review is being edited by another user.", Lock.LockedBy, Lock.ExpiresAt, lockReason: ReviewLockReasons.HeldByOther);
        }
    }

    /// <summary>The caller must hold the current session: same session id and generation, unexpired and not inactive (423 otherwise, with a reason).</summary>
    private void RequireSession(Guid userId, ReviewSessionClaim claim, DateTime now, TimeSpan inactivityTimeout)
    {
        if (claim.SessionId is null || claim.Generation is null)
        {
            throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "A review session is required to change this review.",
                Lock?.LockedBy, Lock?.ExpiresAt, lockReason: Lock is { } held && !held.IsExpired(now) ? ReviewLockReasons.HeldByOther : NoLockReason(null));
        }

        if (Lock is null || Lock.IsExpired(now) || Lock.IsInactive(now, inactivityTimeout))
        {
            throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "The caller does not hold an unexpired lock on this review.", lockReason: NoLockReason(claim.Generation));
        }

        if (Lock.SessionId != claim.SessionId || Lock.Generation != claim.Generation || Lock.LockedBy != userId)
        {
            var reason = claim.Generation < Lock.Generation ? ReviewLockReasons.SessionReplaced : ReviewLockReasons.HeldByOther;
            throw new ReviewDomainException(ReviewFailureKind.LockNotHeld, "This review is being edited by another user.", Lock.LockedBy, Lock.ExpiresAt, lockReason: reason);
        }
    }

    private string NoLockReason(long? claimedGeneration) =>
        LastReleaseReason == "admin" ? ReviewLockReasons.ReleasedByAdmin
        : claimedGeneration < LockGeneration ? ReviewLockReasons.SessionReplaced
        : ReviewLockReasons.SessionExpired;

    private List<DocumentExtractionField> BuildEffective(IReadOnlyDictionary<Guid, FieldChange>? changes, bool approving)
    {
        var result = new List<DocumentExtractionField>(_originalFields.Count);
        var deleted = DraftData?.Deleted;
        var renames = DraftData?.Renames;
        foreach (var original in BaseFields())
        {
            if (deleted is not null && deleted.Contains(original.Id)) continue;
            var field = Clone(original);
            if (renames is not null && renames.TryGetValue(original.Id, out var pinned)) field.FieldName = pinned;
            if (changes is not null && changes.TryGetValue(original.Id, out var change))
            {
                var same = string.Equals(change.FieldValue ?? string.Empty, original.FieldValue ?? string.Empty, StringComparison.Ordinal);
                field.FieldValue = change.FieldValue ?? string.Empty;
                field.Source = ReviewerSource;
                // The stored state wins; inference from value equality is only the fallback for a change that carries no state.
                field.ValidationStatus = (change.State ?? (same ? FieldValidationStatus.Validated : FieldValidationStatus.Modified)).ToString();
                if (change.LocationMetadata is not null)
                {
                    field.LocationMetadata = change.LocationMetadata;
                }

                // A human-entered or human-confirmed value is fully trusted, in drafts as well as on approval.
                field.Confidence = 1.0m;
            }
            else if (IsAiValue(original))
            {
                // Whatever status was stored: reviews opened before this rule follow it too.
                field.ValidationStatus = nameof(FieldValidationStatus.NeedsReview);
            }

            result.Add(field);
        }

        return result;
    }

    /// <summary>True for a value (not an empty field) that AI filled in.</summary>
    public static bool IsAiValue(DocumentExtractionField field) => field.Source == AiSource && !string.IsNullOrEmpty(field.FieldValue);

    /// <summary>The extracted fields followed by the cells the reviewer added: what every edit is measured against.</summary>
    private IEnumerable<DocumentExtractionField> BaseFields() => _originalFields.Concat(DraftData?.Added ?? []);

    private static DocumentExtractionField Clone(DocumentExtractionField f) => new()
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

    private static DocumentExtractionField CloneNormalized(DocumentExtractionField f)
    {
        var clone = Clone(f);
        clone.ValidationStatus = ReviewSummaryCalculator.ParseStatus(f.ValidationStatus).ToString();
        return clone;
    }
}
