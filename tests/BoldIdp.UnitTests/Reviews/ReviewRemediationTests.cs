using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>WP-S004R-01R: audit-complete event payloads, complete emission, snapshot immutability.</summary>
public sealed class ReviewRemediationTests
{
    [Fact]
    public void Created_Carries_Initial_Summary()
    {
        var review = NewReview();
        var created = Assert.IsType<ReviewCreated>(Assert.Single(review.DomainEvents));
        Assert.Equal(review.GetSummary(), created.InitialSummary);
    }

    [Fact]
    public void Approved_Carries_Final_Summary_And_Notes()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), "ok", new[] { "InvoiceNumber" }, Now);
        var e = review.DomainEvents.OfType<ReviewApproved>().Single();
        Assert.Equal("ok", e.ApprovalNotes);
        Assert.Equal(0, e.FinalSummary.IssueCount);
        Assert.Equal(review.GetSummary(), e.FinalSummary);
    }

    [Fact]
    public void Rejected_Carries_Notes()
    {
        var review = InReview();
        review.Reject(UserA, "Bad scan", "unreadable", Now);
        Assert.Equal("unreadable", review.DomainEvents.OfType<ReviewRejected>().Single().Notes);
    }

    [Fact]
    public void DraftSaved_Carries_Notes_Before_After_And_Summary()
    {
        var review = InReview();
        var f = review.OriginalFields.First(x => x.FieldName == "InvoiceNumber");
        review.SaveDraft(UserA, new[] { new FieldChange(f.Id, "INV-9") }, "first", LockDuration, Now);
        review.SaveDraft(UserA, new[] { new FieldChange(f.Id, "INV-9") }, "second", LockDuration, Now);
        var e = review.DomainEvents.OfType<ReviewDraftSaved>().Last();
        Assert.Equal("first", e.NotesBefore);
        Assert.Equal("second", e.NotesAfter);
        Assert.Equal(review.GetSummary(), e.UpdatedSummary);
    }

    [Fact]
    public void FieldModified_Carries_Location_Before_And_After()
    {
        var review = InReview();
        var f = review.OriginalFields.First(x => x.FieldName == "InvoiceNumber");
        const string loc = "{\"PageNumber\":2,\"X\":9,\"Y\":9,\"Width\":9,\"Height\":9}";
        review.SaveDraft(UserA, new[] { new FieldChange(f.Id, "INV-9", loc) }, null, LockDuration, Now);
        var e = review.DomainEvents.OfType<FieldModified>().Single();
        Assert.Equal(f.LocationMetadata, e.BeforeLocationMetadata);
        Assert.Equal(loc, e.AfterLocationMetadata);
    }

    [Fact]
    public void Lock_Renewal_Sets_Renewed_And_Keeps_AcquiredAt()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        Assert.False(review.DomainEvents.OfType<ReviewLocked>().Single().Renewed);
        var later = Now.AddMinutes(5);
        review.AcquireLock(UserA, LockDuration, later);
        Assert.True(review.DomainEvents.OfType<ReviewLocked>().Last().Renewed);
        Assert.Equal(Now, review.Lock!.AcquiredAt);
        Assert.Equal(later.Add(LockDuration), review.Lock.ExpiresAt);
    }

    [Fact]
    public void Release_And_Force_Are_Not_Expired()
    {
        var review = InReview();
        review.ReleaseLock(UserB, true, Now);
        var e = review.DomainEvents.OfType<ReviewUnlocked>().Single();
        Assert.False(e.Expired);
        Assert.True(e.Forced);
    }

    [Fact]
    public void Expired_Lock_Cleanup_On_Reacquire_By_Other_User_Raises_Expired_Unlock()
    {
        var review = InReview();
        var after = Now.Add(LockDuration).AddSeconds(1);
        review.AcquireLock(UserB, LockDuration, after, canManage: true);
        var unlocked = review.DomainEvents.OfType<ReviewUnlocked>().Single();
        Assert.True(unlocked.Expired);
        Assert.Equal(UserA, unlocked.PreviousOwner);
        Assert.Equal(UserB, review.Lock!.LockedBy);
        Assert.Throws<ReviewDomainException>(() => review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, LockDuration, after));
    }

    [Fact]
    public void Expired_Lock_Release_Raises_Expired_Unlock_Once_And_None_When_Absent()
    {
        var review = InReview();
        var after = Now.Add(LockDuration).AddSeconds(1);
        review.ReleaseLock(UserA, false, after);
        Assert.True(Assert.Single(review.DomainEvents.OfType<ReviewUnlocked>()).Expired);
        review.ReleaseLock(UserA, false, after);
        Assert.Single(review.DomainEvents.OfType<ReviewUnlocked>());
    }

    [Fact]
    public void Start_Raises_Assigned_Before_Started_Only_When_Unassigned()
    {
        var review = NewReview();
        review.ClearDomainEvents();
        review.Start(UserA, Now);
        // Phase 1: opening a review no longer assigns the opener.
        Assert.IsType<ReviewStarted>(Assert.Single(review.DomainEvents));
        Assert.Null(review.AssignedTo);

        var assigned = NewReview();
        assigned.Assign(UserB, UserB, Now);
        assigned.ClearDomainEvents();
        assigned.Start(UserB, Now);
        Assert.Single(assigned.DomainEvents);
    }

    [Fact]
    public void Reassign_With_Active_Lock_Force_Unlock_Is_Not_Expired()
    {
        var review = InReview();
        review.Reassign(UserB, "r", UserB, true, Now);
        Assert.False(review.DomainEvents.OfType<ReviewUnlocked>().Single().Expired);
    }

    [Fact]
    public void Every_State_Change_Raises_An_Event()
    {
        var review = NewReview();
        var count = review.DomainEvents.Count;
        review.AcquireLock(UserA, LockDuration, Now);
        Assert.True(review.DomainEvents.Count > count);
        count = review.DomainEvents.Count;
        review.ReleaseLock(UserA, false, Now);
        Assert.True(review.DomainEvents.Count > count);
        review.AcquireLock(UserA, LockDuration, Now);
        count = review.DomainEvents.Count;
        review.Reject(UserA, "r", "n", Now);
        Assert.True(review.DomainEvents.Count > count);
    }

    [Fact]
    public void Mutating_Returned_OriginalFields_Does_Not_Change_State()
    {
        var review = NewReview();
        review.OriginalFields[0].FieldValue = "HACKED";
        review.OriginalFields[0].Confidence = 0.01m;
        Assert.NotEqual("HACKED", review.OriginalFields[0].FieldValue);
    }

    [Fact]
    public void Mutating_Supplied_Create_Fields_Does_Not_Change_State()
    {
        var field = Field("A", "v", 0.9m, FieldValidationStatus.Validated);
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "t", new[] { ReviewReason.LowConfidence }, new[] { field }, Now);
        field.FieldValue = "HACKED";
        Assert.Equal("v", review.OriginalFields[0].FieldValue);
    }

    [Fact]
    public void Mutating_ApprovedData_Fields_Does_Not_Change_State()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now);
        review.ApprovedData!.Fields[0].FieldValue = "HACKED";
        review.GetEffectiveFields()[0].FieldValue = "HACKED";
        Assert.NotEqual("HACKED", review.ApprovedData.Fields[0].FieldValue);
        Assert.NotEqual("HACKED", review.GetEffectiveFields()[0].FieldValue);
    }

    [Fact]
    public void Draft_Snapshot_Is_Read_Only_And_Detached_From_Caller()
    {
        var map = new Dictionary<Guid, FieldChange>();
        var draft = new ReviewDraftData(map, null);
        map[Guid.NewGuid()] = new FieldChange(Guid.NewGuid(), "x");
        Assert.Empty(draft.Changes);
        Assert.False(draft.Changes is IDictionary<Guid, FieldChange> d && !d.IsReadOnly);
    }

    [Fact]
    public void Confidence_Values_Stay_Within_Zero_And_One()
    {
        var review = NewReview();
        Assert.InRange(review.OverallConfidence, 0m, 1m);
        Assert.All(review.GetEffectiveFields(), f => Assert.InRange(f.Confidence, 0m, 1m));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("99")]
    public void Unknown_Legacy_Status_Maps_To_NeedsReview(string? status) =>
        Assert.Equal(FieldValidationStatus.NeedsReview, ReviewSummaryCalculator.ParseStatus(status));
}
