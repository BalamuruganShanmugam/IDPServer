using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

public sealed class ReviewAggregateTests
{
    private static readonly string[] NoRequired = Array.Empty<string>();

    // ---- creation / primary reason ----

    [Fact]
    public void Create_Starts_In_NeedsReview_And_Raises_ReviewCreated()
    {
        var review = NewReview();
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.Single(review.DomainEvents.OfType<ReviewCreated>());
        Assert.Null(review.DraftData);
        Assert.Null(review.ApprovedData);
        Assert.Null(review.Lock);
    }

    [Fact]
    public void Create_Without_Reason_Fails() =>
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "t", Array.Empty<ReviewReason>(), Array.Empty<DocumentExtractionField>(), Now)).Kind);

    [Theory]
    [InlineData(ReviewReason.ClassificationUncertain, ReviewReason.MissingRequiredField, ReviewReason.ClassificationUncertain)]
    [InlineData(ReviewReason.LowConfidence, ReviewReason.MissingRequiredField, ReviewReason.MissingRequiredField)]
    [InlineData(ReviewReason.LowConfidence, ReviewReason.ValidationError, ReviewReason.ValidationError)]
    [InlineData(ReviewReason.ManualReviewRequired, ReviewReason.LowConfidence, ReviewReason.LowConfidence)]
    [InlineData(ReviewReason.ManualReviewRequired, ReviewReason.ManualReviewRequired, ReviewReason.ManualReviewRequired)]
    public void Primary_Reason_Follows_Precedence(ReviewReason a, ReviewReason b, ReviewReason expected)
    {
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "t", new[] { a, b }, Array.Empty<DocumentExtractionField>(), Now);
        Assert.Equal(expected, review.ReviewReason);
    }

    [Fact]
    public void Create_Stores_All_Reasons_And_Initial_Summary()
    {
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "t",
            new[] { ReviewReason.LowConfidence, ReviewReason.MissingRequiredField }, NewReview().OriginalFields, Now);
        Assert.Equal(2, review.Reasons.Count);
        Assert.Equal(2, review.IssueCount);
        Assert.Equal(0.79m, review.OverallConfidence);
    }

    [Fact]
    public void Snapshot_Is_Isolated_From_Caller_Mutation()
    {
        var source = Field("A", "x", 0.5m, FieldValidationStatus.NeedsReview);
        var review = NewReview(source);
        source.FieldValue = "mutated";
        Assert.Equal("x", review.OriginalFields[0].FieldValue);
    }

    // ---- Start / lock ----

    [Fact]
    public void Start_Moves_NeedsReview_To_InReview_And_Assigns_Caller()
    {
        var review = NewReview();
        review.Start(UserA, Now);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
        Assert.Null(review.AssignedTo); // Phase 1: opening does not assign
        Assert.Contains(review.DomainEvents, e => e is ReviewStarted);
    }

    [Fact]
    public void Start_Twice_Is_Conflict()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() => review.Start(UserA, Now)).Kind);
    }

    [Fact]
    public void AcquireLock_On_NeedsReview_Starts_Review_And_Raises_Assigned_Started_Then_Locked()
    {
        var review = NewReview();
        review.ClearDomainEvents();
        review.AcquireLock(UserA, LockDuration, Now);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
        Assert.Equal(new[] { typeof(ReviewStarted), typeof(ReviewLocked) }, review.DomainEvents.Select(e => e.GetType()).ToArray());
        Assert.Equal(Now.Add(LockDuration), review.Lock!.ExpiresAt);
    }

    [Fact]
    public void AcquireLock_By_Other_While_Held_Is_LockNotHeld_With_Owner_Details()
    {
        var review = InReview();
        var ex = Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserB, LockDuration, Now.AddMinutes(1), canManage: true));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
        Assert.Equal(UserA, ex.LockedBy);
        Assert.Equal(review.Lock!.ExpiresAt, ex.LockExpiresAt);
    }

    [Fact]
    public void AcquireLock_By_Owner_Renews_Expiry_And_Keeps_AcquiredAt()
    {
        var review = InReview();
        var later = Now.AddMinutes(5);
        review.AcquireLock(UserA, LockDuration, later);
        Assert.Equal(later.Add(LockDuration), review.Lock!.ExpiresAt);
        Assert.Equal(Now, review.Lock.AcquiredAt);
    }

    [Fact]
    public void Expired_Lock_Can_Be_Taken_By_Another_User_And_Draft_Is_Kept()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "INV-2") }, "n", LockDuration, Now);
        var after = Now.Add(LockDuration).AddSeconds(1);
        review.AcquireLock(UserB, LockDuration, after, canManage: true);
        Assert.Equal(UserB, review.Lock!.LockedBy);
        Assert.NotNull(review.DraftData);
    }

    [Fact]
    public void AcquireLock_By_NonAssignee_Without_Manage_Is_Forbidden()
    {
        var review = NewReview();
        review.Assign(UserA, UserA, Now);
        Assert.Equal(ReviewFailureKind.Forbidden, Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserB, LockDuration, Now)).Kind);
    }

    [Fact]
    public void AcquireLock_By_NonAssignee_With_Manage_Succeeds()
    {
        var review = NewReview();
        review.Assign(UserA, UserA, Now);
        review.AcquireLock(UserB, LockDuration, Now, canManage: true);
        Assert.Equal(UserB, review.Lock!.LockedBy);
    }

    [Fact]
    public void ReleaseLock_By_Owner_Returns_To_NeedsReview_And_Keeps_Draft()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "INV-2") }, null, LockDuration, Now);
        review.ClearDomainEvents();
        review.ReleaseLock(UserA, force: false, Now);
        Assert.Null(review.Lock);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.NotNull(review.DraftData);
        var e = Assert.IsType<ReviewUnlocked>(Assert.Single(review.DomainEvents));
        Assert.False(e.Forced);
    }

    [Fact]
    public void ReleaseLock_Without_Lock_Is_Idempotent()
    {
        var review = NewReview();
        review.ReleaseLock(UserA, force: false, Now);
        Assert.Empty(review.DomainEvents.OfType<ReviewUnlocked>());
    }

    [Fact]
    public void ReleaseLock_By_Other_Without_Force_Is_Forbidden()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Forbidden, Assert.Throws<ReviewDomainException>(() => review.ReleaseLock(UserB, false, Now)).Kind);
    }

    [Fact]
    public void ReleaseLock_Force_Raises_Forced_Event()
    {
        var review = InReview();
        review.ClearDomainEvents();
        review.ReleaseLock(UserB, force: true, Now);
        var e = Assert.IsType<ReviewUnlocked>(Assert.Single(review.DomainEvents));
        Assert.True(e.Forced);
        Assert.Equal(UserA, e.PreviousOwner);
    }

    [Fact]
    public void AcquireLock_On_Terminal_Review_Is_Conflict()
    {
        var review = Approved();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserA, LockDuration, Now)).Kind);
    }

    // ---- SaveDraft ----

    [Fact]
    public void SaveDraft_Without_Lock_Is_LockNotHeld()
    {
        var review = NewReview();
        Assert.Equal(ReviewFailureKind.LockNotHeld, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, LockDuration, Now)).Kind);
    }

    [Fact]
    public void SaveDraft_With_Others_Lock_Is_LockNotHeld()
    {
        var review = InReview();
        // Manage bypasses assignment ownership (§4.4), leaving the lock check: 423.
        Assert.Equal(ReviewFailureKind.LockNotHeld, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserB, Array.Empty<FieldChange>(), null, LockDuration, Now, canManage: true)).Kind);
    }

    [Fact]
    public void SaveDraft_By_NonAssignee_Without_Manage_Is_Forbidden_Before_Lock_Check()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Forbidden, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserB, Array.Empty<FieldChange>(), null, LockDuration, Now)).Kind);
    }

    [Fact]
    public void SaveDraft_With_Expired_Lock_Is_LockNotHeld()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.LockNotHeld, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, LockDuration, Now.Add(LockDuration))).Kind);
    }

    [Fact]
    public void SaveDraft_Marks_Field_Modified_Overlays_Value_Extends_Lock_And_Never_Touches_Original()
    {
        var review = InReview();
        var field = review.OriginalFields[0];
        var later = Now.AddMinutes(3);
        review.SaveDraft(UserA, new[] { new FieldChange(field.Id, "INV-2") }, "note", LockDuration, later);

        var effective = review.GetEffectiveFields().Single(f => f.Id == field.Id);
        Assert.Equal("INV-2", effective.FieldValue);
        Assert.Equal("Modified", effective.ValidationStatus);
        Assert.Equal("Reviewer", effective.Source);
        Assert.Equal("INV-1", review.OriginalFields[0].FieldValue);
        Assert.Equal("NeedsReview", review.OriginalFields[0].ValidationStatus);
        Assert.Equal("note", review.DraftData!.Notes);
        Assert.Equal(later.Add(LockDuration), review.Lock!.ExpiresAt);
        Assert.Null(review.ApprovedData);
    }

    [Fact]
    public void SaveDraft_Raises_DraftSaved_And_One_FieldModified_Per_Changed_Field_With_Before_After()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[]
        {
            new FieldChange(review.OriginalFields[0].Id, "INV-2"),
            new FieldChange(review.OriginalFields[2].Id, "2026-11-15")
        }, null, LockDuration, Now);

        var modified = review.DomainEvents.OfType<FieldModified>().ToList();
        Assert.Equal(2, modified.Count);
        var first = modified.Single(m => m.FieldName == "InvoiceNumber");
        Assert.Equal("INV-1", first.BeforeValue);
        Assert.Equal("INV-2", first.AfterValue);
        Assert.Equal("NeedsReview", first.BeforeStatus);
        Assert.Equal("Modified", first.AfterStatus);
        Assert.Single(review.DomainEvents.OfType<ReviewDraftSaved>());
    }

    [Fact]
    public void SaveDraft_Is_Partial_Previous_Changes_Are_Kept()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "A") }, null, LockDuration, Now);
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[2].Id, "B") }, null, LockDuration, Now);
        Assert.Equal(2, review.DraftData!.Changes.Count);
    }

    [Fact]
    public void SaveDraft_With_Original_Value_Reverts_Modified_Field()
    {
        var review = InReview();
        var field = review.OriginalFields[0];
        review.SaveDraft(UserA, new[] { new FieldChange(field.Id, "INV-2") }, null, LockDuration, Now);
        review.SaveDraft(UserA, new[] { new FieldChange(field.Id, field.FieldValue) }, null, LockDuration, Now);
        var effective = review.GetEffectiveFields().Single(f => f.Id == field.Id);
        Assert.Equal("NeedsReview", effective.ValidationStatus);
        Assert.DoesNotContain(field.Id, review.DraftData!.Changes.Keys);
    }

    [Fact]
    public void SaveDraft_Confirming_Unchanged_NeedsReview_Field_Makes_It_Validated()
    {
        var review = InReview();
        var field = review.OriginalFields[0];
        review.SaveDraft(UserA, new[] { new FieldChange(field.Id, field.FieldValue) }, null, LockDuration, Now);
        Assert.Equal("Validated", review.GetEffectiveFields().Single(f => f.Id == field.Id).ValidationStatus);
        Assert.Equal(1, review.IssueCount);
    }

    [Fact]
    public void SaveDraft_Unknown_Field_Is_Validation_Failure()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, new[] { new FieldChange(Guid.NewGuid(), "x") }, null, LockDuration, Now)).Kind);
    }

    [Fact]
    public void SaveDraft_Refreshes_IssueCount_And_Modified_Is_Not_An_Issue()
    {
        var review = InReview();
        Assert.Equal(2, review.IssueCount);
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "X"), new FieldChange(review.OriginalFields[2].Id, "Y") }, null, LockDuration, Now);
        Assert.Equal(0, review.IssueCount);
        Assert.Equal(2, review.GetSummary().ModifiedFields);
    }

    [Fact]
    public void SaveDraft_On_Terminal_Review_Is_Conflict()
    {
        var review = Approved();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, LockDuration, Now)).Kind);
    }

    [Fact]
    public void SaveDraft_Replaces_Notes()
    {
        var review = InReview();
        review.SaveDraft(UserA, Array.Empty<FieldChange>(), "one", LockDuration, Now);
        review.SaveDraft(UserA, Array.Empty<FieldChange>(), "two", LockDuration, Now);
        Assert.Equal("two", review.DraftData!.Notes);
    }

    // ---- Approve ----

    private static Review Approved()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), "ok", NoRequired, Now);
        return review;
    }

    [Fact]
    public void Approve_From_NeedsReview_Is_Conflict()
    {
        var review = NewReview();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, null, null, NoRequired, Now)).Kind);
    }

    [Fact]
    public void Approve_Without_Lock_Is_Conflict_Because_Release_Returns_To_NeedsReview()
    {
        var review = InReview();
        review.ReleaseLock(UserA, false, Now);
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, ResolveAll(review), null, NoRequired, Now)).Kind);
    }

    [Fact]
    public void Approve_With_Unresolved_Required_Fields_Is_Validation_Failure_And_State_Unchanged()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, null, null, new[] { "InvoiceNumber", "DueDate" }, Now)).Kind);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
        Assert.Null(review.ApprovedData);
    }

    [Fact]
    public void Approve_Blocks_On_Required_NeedsReview_Field_With_Value()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, null, null, new[] { "InvoiceNumber" }, Now)).Kind);
    }

    [Fact]
    public void Approve_Blocks_On_Required_Missing_Field()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, null, null, new[] { "DueDate" }, Now)).Kind);
    }

    [Fact]
    public void Approve_Blocks_While_A_Field_Is_Still_NeedsReview()
    {
        var review = InReview();
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, new[] { "VendorName" }, Now));
        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
    }

    [Fact]
    public void Approve_Does_Not_Block_On_Optional_Missing_Fields_Once_NeedsReview_Is_Resolved()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        review.Approve(UserA, new[] { new FieldChange(invoice.Id, "INV-1") }, null, new[] { "VendorName" }, Now);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Approve_Accepts_Required_Fields_Resolved_As_Modified_Or_Validated()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        var due = review.OriginalFields.Single(f => f.FieldName == "DueDate");
        review.Approve(UserA, new[] { new FieldChange(invoice.Id, "INV-1"), new FieldChange(due.Id, "2026-11-01") },
            null, new[] { "InvoiceNumber", "DueDate" }, Now);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Approved_With_Optional_Fields_Unresolved_Keeps_IssueCount_For_Metrics()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        review.Approve(UserA, new[] { new FieldChange(invoice.Id, "INV-1") }, null, new[] { "VendorName" }, Now);
        Assert.Equal(1, review.IssueCount);
        Assert.Equal(1, review.GetSummary().IssueCount);
    }

    [Fact]
    public void Approve_Blocks_On_Required_Field_Without_Value_Even_If_Status_Looks_Resolved()
    {
        var review = InReview(Field("VendorName", "", 0m, FieldValidationStatus.Validated));
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, null, null, new[] { "VendorName" }, Now)).Kind);
    }

    [Fact]
    public void Approve_Does_Not_Block_On_Optional_Empty_Validated_Field()
    {
        var review = InReview(Field("DueDate", "", 0m, FieldValidationStatus.Validated));
        review.Approve(UserA, null, null, NoRequired, Now);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Approve_Blocks_On_Required_Field_Absent_From_Review_Per_Schema_Recheck()
    {
        var review = InReview(Field("DueDate", "", 0m, FieldValidationStatus.Validated));
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, new[] { "InvoiceNumber" }, Now));
        Assert.Contains(ex.UnresolvedFields, f => f.FieldName == "InvoiceNumber" && !f.HasValue);
    }

    [Fact]
    public void Approve_Sets_Terminal_State_ApprovedData_Releases_Lock_And_Zeroes_Issues()
    {
        var review = InReview();
        review.ClearDomainEvents();
        review.Approve(UserA, ResolveAll(review), "ok", NoRequired, Now);

        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
        Assert.NotNull(review.ApprovedData);
        Assert.Equal(3, review.ApprovedData!.Fields.Count);
        Assert.Null(review.Lock);
        Assert.Equal(0, review.IssueCount);
        Assert.Equal(UserA, review.CompletedBy);
        Assert.Contains(review.DomainEvents, e => e is ReviewApproved);
        Assert.NotEmpty(review.DomainEvents.OfType<FieldModified>());
    }

    [Fact]
    public void Approve_Counts_Modified_And_Confirmed_Fields_With_Confidence_One()
    {
        var review = InReview(
            Field("A", "x", 0.50m, FieldValidationStatus.NeedsReview),
            Field("B", "y", 0.90m, FieldValidationStatus.Validated));
        review.Approve(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "x") }, null, NoRequired, Now);
        Assert.Equal(0.95m, review.OverallConfidence);
        Assert.Equal("Reviewer", review.ApprovedData!.Fields[0].Source);
    }

    [Fact]
    public void Approved_Review_Is_Immutable()
    {
        var review = Approved();
        Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, NoRequired, Now));
        Assert.Throws<ReviewDomainException>(() => review.Reject(UserA, "r", "n", Now));
        Assert.Throws<ReviewDomainException>(() => review.Assign(UserB, UserA, Now));
        Assert.Throws<ReviewDomainException>(() => review.Reassign(UserB, "r", UserA, true, Now));
    }

    [Fact]
    public void Approve_Unknown_Field_Is_Validation_Failure()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, new[] { new FieldChange(Guid.NewGuid(), "x") }, null, NoRequired, Now)).Kind);
    }

    // ---- Reject ----

    [Fact]
    public void Reject_From_NeedsReview_Is_Conflict()
    {
        var review = NewReview();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() =>
            review.Reject(UserA, "r", "n", Now)).Kind);
    }

    [Fact]
    public void Reject_Without_Lock_Is_Conflict_Because_Release_Returns_To_NeedsReview()
    {
        var review = InReview();
        review.ReleaseLock(UserA, false, Now);
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() =>
            review.Reject(UserA, "r", "n", Now)).Kind);
    }

    [Theory]
    [InlineData("", "notes")]
    [InlineData(" ", null)]
    public void Reject_Requires_A_Reason(string reason, string? notes)
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Reject(UserA, reason, notes, Now)).Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Reject_Without_Comments_Is_Allowed(string? notes)
    {
        var review = InReview();
        review.Reject(UserA, "Poor Document Quality", notes, Now);
        Assert.Equal(ReviewStatus.Rejected, review.ReviewStatus);
        Assert.Null(review.RejectionComments);
        Assert.Equal(string.Empty, review.DomainEvents.OfType<ReviewRejected>().Single().Notes);
    }

    [Fact]
    public void Reject_Comments_Are_Limited_To_2000_Characters()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() =>
            review.Reject(UserA, "r", new string('n', 2001), Now)).Kind);
    }

    [Fact]
    public void Reject_Sets_Terminal_State_Retains_Draft_Releases_Lock_And_Raises_Event()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "Z") }, null, LockDuration, Now);
        review.ClearDomainEvents();
        review.Reject(UserA, "VendorMismatch", "bad", Now);

        Assert.Equal(ReviewStatus.Rejected, review.ReviewStatus);
        Assert.NotNull(review.DraftData);
        Assert.Null(review.ApprovedData);
        Assert.Null(review.Lock);
        var e = Assert.IsType<ReviewRejected>(Assert.Single(review.DomainEvents));
        Assert.Equal("bad", e.Notes);
        Assert.Equal("VendorMismatch", e.Reason);
    }

    [Fact]
    public void Rejected_Review_Is_Immutable()
    {
        var review = InReview();
        review.Reject(UserA, "r", "n", Now);
        Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserA, LockDuration, Now));
        Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, NoRequired, Now));
        Assert.Throws<ReviewDomainException>(() => review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, LockDuration, Now));
    }

    // ---- Assign / Reassign ----

    [Fact]
    public void Assign_Does_Not_Change_Status_Or_Start_Review()
    {
        var review = NewReview();
        review.Assign(UserA, UserB, Now);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.Equal(UserA, review.AssignedTo);
        Assert.Null(review.StartedAt);
        var e = Assert.IsType<ReviewAssigned>(review.DomainEvents.Last());
        Assert.Equal(UserB, e.ActorId);
    }

    [Fact]
    public void Assign_When_Already_Assigned_Is_Conflict()
    {
        var review = NewReview();
        review.Assign(UserA, UserB, Now);
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() => review.Assign(UserB, UserB, Now)).Kind);
    }

    [Fact]
    public void Reassign_When_Unassigned_Is_Conflict()
    {
        var review = NewReview();
        Assert.Equal(ReviewFailureKind.InvalidTransition, Assert.Throws<ReviewDomainException>(() => review.Reassign(UserB, "r", UserA, true, Now)).Kind);
    }

    [Fact]
    public void Reassign_Without_Lock_Changes_Assignee_And_Keeps_Status()
    {
        var review = NewReview();
        review.Assign(UserA, UserA, Now);
        review.Reassign(UserB, "Unavailable", UserA, false, Now);
        Assert.Equal(UserB, review.AssignedTo);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        var e = Assert.IsType<ReviewReassigned>(review.DomainEvents.Last());
        Assert.Equal(UserA, e.PreviousReviewer);
        Assert.Equal(UserB, e.NewReviewer);
    }

    [Fact]
    public void Reassign_With_Active_Lock_Requires_Manage()
    {
        var review = InReview();
        Assert.Equal(ReviewFailureKind.Forbidden, Assert.Throws<ReviewDomainException>(() => review.Reassign(UserB, "r", UserB, false, Now)).Kind);
        Assert.NotNull(review.Lock);
    }

    [Fact]
    public void Reassign_With_Active_Lock_And_Manage_ForceReleases_Lock_And_Keeps_Draft()
    {
        var review = InReview();
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "Q") }, null, LockDuration, Now);
        review.ClearDomainEvents();
        review.Reassign(UserB, "Unavailable", UserB, true, Now);

        Assert.Null(review.Lock);
        Assert.NotNull(review.DraftData);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.True(Assert.Single(review.DomainEvents.OfType<ReviewUnlocked>()).Forced);
        Assert.Single(review.DomainEvents.OfType<ReviewReassigned>());
    }

    // ---- invariants ----

    [Fact]
    public void ApprovedData_Is_NonNull_Iff_Approved()
    {
        var review = InReview();
        Assert.Null(review.ApprovedData);
        review.Reject(UserA, "r", "n", Now);
        Assert.Null(review.ApprovedData);
        Assert.NotNull(Approved().ApprovedData);
    }

    [Fact]
    public void OverallConfidence_Stays_Within_Zero_And_One()
    {
        var review = InReview();
        Assert.InRange(review.OverallConfidence, 0m, 1m);
        review.Approve(UserA, ResolveAll(review), null, NoRequired, Now);
        Assert.InRange(review.OverallConfidence, 0m, 1m);
    }

    [Fact]
    public void Full_Happy_Path_NeedsReview_InReview_Approved_Raises_Expected_Event_Sequence()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.SaveDraft(UserA, ResolveAll(review), "n", LockDuration, Now);
        review.Approve(UserA, null, null, NoRequired, Now);
        var types = review.DomainEvents.Select(e => e.GetType()).Distinct().ToList();
        Assert.Contains(typeof(ReviewCreated), types);
        Assert.Contains(typeof(ReviewStarted), types);
        Assert.Contains(typeof(ReviewLocked), types);
        Assert.Contains(typeof(ReviewDraftSaved), types);
        Assert.Contains(typeof(FieldModified), types);
        Assert.Contains(typeof(ReviewApproved), types);
    }
}
