using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>R5: one explicit, verified test per review event (10). Each maps the event, signs it and verifies the signature.</summary>
public class ReviewAuditEventCoverageTests
{
    private static readonly Guid Rid = Guid.NewGuid();
    private static readonly Guid Fid = Guid.NewGuid();
    private static readonly ReviewSummary Summary = NewReview().GetSummary();

    private static ReviewAudit Check(ReviewDomainEvent e, string expectedType, Guid? expectedActor)
    {
        var audit = ReviewAuditMapper.ToAudit(e, "corr-1");
        Assert.Equal(expectedType, audit.EventType);
        Assert.Equal(Rid, audit.ReviewId);
        Assert.Equal(Tenant, audit.TenantId);
        Assert.Equal(expectedActor, audit.UserId);
        Assert.Equal("corr-1", audit.Metadata[ReviewAuditMapper.CorrelationKey]);
        Assert.Equal(DateTimeKind.Utc, audit.OccurredAt.Kind);
        var signed = TestIntegrity.Service.Sign(audit);
        Assert.True(TestIntegrity.Service.Verify(signed));
        return signed;
    }

    [Fact]
    public void ReviewCreated_Is_Audited() =>
        Assert.Equal("LowConfidence", Check(new ReviewCreated(Rid, Tenant, Guid.NewGuid(), Guid.NewGuid(), ReviewReason.LowConfidence, new[] { ReviewReason.LowConfidence }, Summary, Now), "ReviewCreated", null).Metadata["primaryReason"]);

    [Fact]
    public void ReviewAssigned_Is_Audited() =>
        Assert.Equal(UserB.ToString(), Check(new ReviewAssigned(Rid, Tenant, UserA, UserB, Now), "ReviewAssigned", UserA).Metadata["assignedTo"]);

    [Fact]
    public void ReviewReassigned_Is_Audited() =>
        Assert.Equal("coverage", Check(new ReviewReassigned(Rid, Tenant, UserA, UserA, UserB, "coverage", Now), "ReviewReassigned", UserA).Metadata["reason"]);

    [Fact]
    public void ReviewStarted_Is_Audited() =>
        Assert.Equal("InReview", Check(new ReviewStarted(Rid, Tenant, UserA, Now), "ReviewStarted", UserA).Metadata["statusAfter"]);

    [Fact]
    public void FieldModified_Is_Audited_With_Typed_FieldId()
    {
        var a = Check(new FieldModified(Rid, Tenant, UserA, Fid, "InvoiceNumber", "A", "B", "NeedsReview", "Corrected", null, null, Now), "FieldModified", UserA);
        Assert.Equal(Fid, a.FieldId);
        Assert.Equal("B", a.Metadata["afterValue"]);
    }

    [Fact]
    public void FieldValidated_Is_Audited_With_Typed_FieldId()
    {
        var a = Check(new FieldValidated(Rid, Tenant, UserA, Fid, "InvoiceNumber", "A", "A", "NeedsReview", "Validated", null, null, Now), "FieldValidated", UserA);
        Assert.Equal(Fid, a.FieldId);
        Assert.Equal("A", a.Metadata["afterValue"]);
    }

    [Fact]
    public void FieldCorrected_Is_Audited_With_Typed_FieldId()
    {
        var a = Check(new FieldCorrected(Rid, Tenant, UserA, Fid, "Tax", "700", "787.50", "NeedsReview", "Modified", null, null, Now), "FieldCorrected", UserA);
        Assert.Equal(Fid, a.FieldId);
        Assert.Equal("787.50", a.Metadata["afterValue"]);
    }

    [Fact]
    public void ReviewDraftSaved_Is_Audited() =>
        Assert.Equal("2", Check(new ReviewDraftSaved(Rid, Tenant, UserA, 2, null, "n", Summary, Now), "ReviewDraftSaved", UserA).Metadata["changedFieldCount"]);

    [Fact]
    public void ReviewLocked_Is_Audited() =>
        Assert.Equal("False", Check(new ReviewLocked(Rid, Tenant, UserA, Now.AddMinutes(15), false, Now), "ReviewLocked", UserA).Metadata["renewed"]);

    [Fact]
    public void ReviewUnlocked_Is_Audited() =>
        Assert.Equal("True", Check(new ReviewUnlocked(Rid, Tenant, UserB, UserA, true, false, Now), "ReviewUnlocked", UserB).Metadata["forced"]);

    [Fact]
    public void ReviewApproved_Is_Audited() =>
        Assert.Equal("Approved", Check(new ReviewApproved(Rid, Tenant, UserA, Summary, "ok", Now), "ReviewApproved", UserA).Metadata["statusAfter"]);

    [Fact]
    public void ReviewCompleted_Is_Audited()
    {
        var a = Check(new ReviewCompleted(Rid, Tenant, UserA, Guid.NewGuid(), Now), "ReviewCompleted", UserA);
        Assert.Equal("Approved", a.Metadata["decision"]);
    }

    [Fact]
    public void ReviewApprovalOverridden_Is_Audited() =>
        Assert.Equal("Vendor confirmed", Check(new ReviewApprovalOverridden(Rid, Tenant, UserA, "Vendor confirmed", [new ApprovalRuleIssue("InvoiceNumber", "inv-pattern", "pattern", "error", "m")], Now), "ReviewApprovalOverridden", UserA).Metadata["reason"]);

    [Fact]
    public void ReviewRejected_Is_Audited() =>
        Assert.Equal("bad scan", Check(new ReviewRejected(Rid, Tenant, UserA, "bad scan", true, "n", Now), "ReviewRejected", UserA).Metadata["reason"]);

    [Fact]
    public void Every_Domain_Event_Type_Has_A_Coverage_Test()
    {
        var events = typeof(ReviewDomainEvent).Assembly.GetTypes().Where(t => t.IsSealed && typeof(ReviewDomainEvent).IsAssignableFrom(t)).Select(t => t.Name).OrderBy(x => x);
        var tests = typeof(ReviewAuditEventCoverageTests).GetMethods().Where(m => m.Name.EndsWith("_Is_Audited") || m.Name.EndsWith("_Is_Audited_With_Typed_FieldId")).Select(m => m.Name.Split('_')[0]).OrderBy(x => x);
        Assert.Equal(events, tests);
    }
}
