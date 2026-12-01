using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Approval and rejection each keep their own actor, time, reason and comments.</summary>
public sealed class ReviewDecisionAuditTests
{
    private static readonly string[] NoRequired = [];

    private static Review InReview()
    {
        var review = NewReview();
        review.Start(UserA, Now);
        review.AcquireLock(UserA, TimeSpan.FromMinutes(5), Now);
        return review;
    }

    [Fact]
    public void Approve_records_approver_time_and_comments_and_leaves_rejection_empty()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), "Verified against document.", NoRequired, Now);

        Assert.Equal(UserA, review.ApprovedBy);
        Assert.Equal(Now, review.ApprovedAt);
        Assert.Equal("Verified against document.", review.ApprovalComments);
        Assert.Null(review.RejectedBy);
        Assert.Null(review.RejectedAt);
        Assert.Null(review.RejectionReason);
        Assert.Null(review.RejectionComments);
    }

    [Fact]
    public void Reject_records_rejector_time_reason_and_comments_and_leaves_approval_empty()
    {
        var review = InReview();
        review.Reject(UserA, "Incorrect Extraction", false, "Claim number incorrect.", Now);

        Assert.Equal(UserA, review.RejectedBy);
        Assert.Equal(Now, review.RejectedAt);
        Assert.Equal("Incorrect Extraction", review.RejectionReason);
        Assert.Equal("Claim number incorrect.", review.RejectionComments);
        Assert.Null(review.ApprovedBy);
        Assert.Null(review.ApprovedAt);
        Assert.Null(review.ApprovalComments);
    }
}
