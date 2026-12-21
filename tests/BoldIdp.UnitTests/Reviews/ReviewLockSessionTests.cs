using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Phase 1 lock sessions, lease, heartbeat, inactivity and takeover (TC-001, 007, 009-011, 016, 018, 019, 021).</summary>
public sealed class ReviewLockSessionTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(90);

    private static ReviewSessionClaim Claim(Review r) => new(r.Lock!.SessionId, r.Lock.Generation);

    [Fact]
    public void Tc001_Open_Takes_Lock_With_New_Session_And_Moves_To_InReview()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
        Assert.NotNull(review.Lock!.SessionId);
        Assert.Equal(1, review.Lock.Generation);
        Assert.Null(review.AssignedTo);
    }

    [Fact]
    public void Second_User_Is_Refused_With_HeldByOther()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var ex = Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserB, Lease, Now.AddSeconds(5)));
        Assert.Equal(ReviewLockReasons.HeldByOther, ex.LockReason);
    }

    [Fact]
    public void Second_Tab_Of_Same_User_Is_Refused_When_Legacy_Renewal_Is_Off()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var ex = Assert.Throws<ReviewDomainException>(() => review.AcquireLock(UserA, Lease, Now.AddSeconds(5), allowLegacyRenewal: false));
        Assert.Equal(ReviewLockReasons.HeldByOther, ex.LockReason);
    }

    [Fact]
    public void Heartbeat_Extends_Lease_And_Only_Active_Heartbeats_Reset_Inactivity()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var claim = Claim(review);

        var idle = review.Heartbeat(UserA, claim, userActive: false, Lease, Now.AddSeconds(30));
        Assert.Equal(Now.AddSeconds(30).Add(Lease), idle.ExpiresAt);
        Assert.Equal(Now, idle.LastActivityAt);

        var active = review.Heartbeat(UserA, claim, userActive: true, Lease, Now.AddSeconds(60));
        Assert.Equal(Now.AddSeconds(60), active.LastActivityAt);
        Assert.Equal(Now.AddSeconds(60).Add(Lease), active.ExpiresAt);
    }

    [Fact]
    public void Tc010_011_Lease_Expiry_Releases_To_NeedsReview_And_Keeps_Saved_Draft()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        review.SaveDraft(UserA, new[] { new FieldChange(review.OriginalFields[0].Id, "SAVED") }, null, Lease, Now.AddSeconds(10), session: Claim(review));
        review.ClearDomainEvents();

        Assert.False(review.ReleaseExpiredLock(UserA, Now.AddSeconds(99)));
        Assert.True(review.ReleaseExpiredLock(UserA, Now.AddSeconds(101)));
        Assert.Null(review.Lock);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.NotNull(review.DraftData);
        var e = Assert.IsType<ReviewUnlocked>(Assert.Single(review.DomainEvents));
        Assert.True(e.Expired);
        Assert.Equal("expired", e.Reason);
    }

    [Fact]
    public void Tc016_Inactivity_Releases_Even_While_Heartbeats_Keep_The_Lease_Alive()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var claim = Claim(review);
        for (var s = 30; s < 20 * 60; s += 30)
        {
            review.Heartbeat(UserA, claim, userActive: false, Lease, Now.AddSeconds(s));
        }

        review.ClearDomainEvents();
        Assert.True(review.ReleaseExpiredLock(UserA, Now.AddMinutes(20)));
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.Equal("inactivity", Assert.IsType<ReviewUnlocked>(Assert.Single(review.DomainEvents)).Reason);
    }

    [Fact]
    public void Tc018_Takeover_After_Expiry_Works_For_Unassigned_Review_And_Raises_Takeover_Info()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var oldClaim = Claim(review);
        review.ClearDomainEvents();

        review.AcquireLock(UserB, Lease, Now.AddSeconds(200));
        Assert.Equal(UserB, review.Lock!.LockedBy);
        Assert.Equal(2, review.Lock.Generation);
        var locked = review.DomainEvents.OfType<ReviewLocked>().Single();
        Assert.Equal(UserA, locked.TakenOverFrom);
        Assert.NotEqual(oldClaim.SessionId, review.Lock.SessionId);
    }

    [Fact]
    public void Tc019_Old_Session_Cannot_Save_After_Takeover()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var oldClaim = Claim(review);
        review.AcquireLock(UserB, Lease, Now.AddSeconds(200));

        var ex = Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, Lease, Now.AddSeconds(201), session: oldClaim));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
        Assert.Equal(ReviewLockReasons.SessionReplaced, ex.LockReason);
    }

    [Fact]
    public void Expired_Session_Cannot_Save_Or_Heartbeat_And_Reason_Is_SessionExpired()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var claim = Claim(review);

        var save = Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, Array.Empty<FieldChange>(), null, Lease, Now.AddSeconds(100), session: claim));
        Assert.Equal(ReviewLockReasons.SessionExpired, save.LockReason);
        Assert.Throws<ReviewDomainException>(() => review.Heartbeat(UserA, claim, true, Lease, Now.AddSeconds(100)));
    }

    [Fact]
    public void Heartbeat_By_Other_User_Or_Wrong_Generation_Is_Refused()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        var claim = Claim(review);
        Assert.Throws<ReviewDomainException>(() => review.Heartbeat(UserB, claim, true, Lease, Now.AddSeconds(5)));
        Assert.Throws<ReviewDomainException>(() => review.Heartbeat(UserA, claim with { Generation = 99 }, true, Lease, Now.AddSeconds(5)));
    }

    [Fact]
    public void Tc021_Approve_With_Session_Releases_Lock_And_Completes()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        review.Approve(UserA, ResolveAll(review), "ok", Array.Empty<string>(), Now.AddSeconds(10), session: Claim(review));
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
        Assert.Null(review.Lock);
    }

    [Fact]
    public void Release_With_Stale_Session_Is_Ignored_And_Forced_Admin_Release_Is_Audited()
    {
        var review = NewReview();
        review.AcquireLock(UserA, Lease, Now);
        review.ReleaseLock(UserA, false, Now.AddSeconds(1), sessionId: Guid.NewGuid(), reason: "pageClose");
        Assert.NotNull(review.Lock);

        review.ClearDomainEvents();
        review.ReleaseLock(UserB, true, Now.AddSeconds(2), reason: "admin");
        Assert.Null(review.Lock);
        var e = Assert.IsType<ReviewUnlocked>(Assert.Single(review.DomainEvents));
        Assert.True(e.Forced);
        Assert.Equal("admin", e.Reason);
    }
}
