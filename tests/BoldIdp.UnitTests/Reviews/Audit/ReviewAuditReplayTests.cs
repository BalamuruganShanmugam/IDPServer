using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>R4: audit history reconstructs field state progression (single, multiple, revert, ordering, lifecycle).</summary>
public class ReviewAuditReplayTests
{
    private static async Task<(Review Review, IReadOnlyList<ReviewAudit> Audit)> Run(params (Func<Review, Guid> Field, string Value, int Minute)[] edits)
    {
        var review = InReview();
        var audit = new InMemoryReviewAuditRepository();
        var drain = new ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        foreach (var (field, value, minute) in edits)
        {
            review.SaveDraft(UserA, new[] { new FieldChange(field(review), value) }, null, LockDuration, Now.AddMinutes(minute));
            await drain.DrainAsync(review, "corr");
        }

        return (review, await audit.GetAuditHistoryAsync(Tenant, review.Id));
    }

    private static Guid Invoice(Review r) => r.OriginalFields.Single(f => f.FieldName == "InvoiceNumber").Id;

    private static Guid Vendor(Review r) => r.OriginalFields.Single(f => f.FieldName == "VendorName").Id;

    [Fact]
    public async Task Single_Field_Modification_Is_Replayed()
    {
        var (review, audit) = await Run((Invoice, "INV-2", 1));
        var result = ReviewAuditReplay.Replay(audit);
        var state = Assert.Single(result.Fields).Value;
        Assert.True(result.IsConsistent);
        Assert.Equal("INV-2", state.Value);
        Assert.Equal("INV-1", state.History.Single().Before);
        Assert.Equal(review.GetEffectiveFields().Single(f => f.Id == state.FieldId).FieldValue, state.Value);
    }

    [Fact]
    public async Task Multiple_Field_Modifications_Are_Replayed_Per_Field()
    {
        var (review, audit) = await Run((Invoice, "INV-2", 1), (Vendor, "Globex", 2));
        var result = ReviewAuditReplay.Replay(audit);
        Assert.True(result.IsConsistent);
        Assert.Equal(2, result.Fields.Count);
        foreach (var f in review.GetEffectiveFields().Where(f => result.Fields.ContainsKey(f.Id)))
        {
            Assert.Equal(f.FieldValue, result.Fields[f.Id].Value);
        }
    }

    [Fact]
    public async Task Revert_To_Previous_Value_Is_Detected()
    {
        var (_, audit) = await Run((Invoice, "INV-2", 1), (Invoice, "INV-1", 2));
        var state = Assert.Single(ReviewAuditReplay.Replay(audit).Fields).Value;
        Assert.Equal("INV-1", state.Value);
        Assert.Equal(new[] { false, true }, state.History.Select(h => h.IsRevert));
    }

    [Fact]
    public async Task Replay_Is_Chronological_Regardless_Of_Input_Order()
    {
        var (_, audit) = await Run((Invoice, "INV-2", 1), (Invoice, "INV-3", 2), (Invoice, "INV-4", 3));
        var shuffled = audit.Reverse().ToArray();
        var result = ReviewAuditReplay.Replay(shuffled);
        Assert.True(result.IsConsistent);
        var state = Assert.Single(result.Fields).Value;
        Assert.Equal(new[] { "INV-2", "INV-3", "INV-4" }, state.History.Select(h => h.After));
        Assert.Equal(state.History.Select(h => h.OccurredAt).OrderBy(x => x), state.History.Select(h => h.OccurredAt));
    }

    [Fact]
    public async Task Complete_Field_Lifecycle_Is_Reconstructed_From_Original_To_Final()
    {
        var (review, audit) = await Run((Invoice, "INV-2", 1), (Invoice, "INV-3", 2), (Invoice, "INV-1", 3));
        var id = Invoice(review);
        var result = ReviewAuditReplay.Replay(audit, new Dictionary<Guid, string?> { [id] = "INV-1" });
        Assert.True(result.IsConsistent);
        var state = result.Fields[id];
        Assert.Equal(new string?[] { "INV-1", "INV-2", "INV-3" }, state.History.Select(h => h.Before));
        Assert.Equal(new string?[] { "INV-2", "INV-3", "INV-1" }, state.History.Select(h => h.After));
        Assert.Equal("INV-1", state.Value);
    }

    [Fact]
    public async Task Broken_Continuity_Is_Reported()
    {
        var (_, audit) = await Run((Invoice, "INV-2", 1), (Invoice, "INV-3", 2));
        var gap = audit.Where(a => a.EventType == nameof(FieldModified)).OrderBy(a => a.OccurredAt).Skip(1).ToArray();
        var result = ReviewAuditReplay.Replay(gap, new Dictionary<Guid, string?> { [gap[0].FieldId!.Value] = "INV-1" });
        Assert.False(result.IsConsistent);
    }
}
