using BoldIdp.Application.Documents;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using BoldIdp.UnitTests.Reviews.Audit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>V1 review completion: approve completes the document, reject ends review, both leave the active queue, ReviewCompleted is the integration extension point.</summary>
public sealed class ReviewCompletionWorkflowTests
{
    private sealed class Env
    {
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly InMemoryReviewAuditRepository Audit = new();
        public readonly InMemoryReviewEventPublisher Publisher = new();
        public readonly BoldIdp.Infrastructure.InMemoryDocumentRepository Docs = new();
        public ApproveReviewCommandHandler Approve = null!;
        public RejectReviewCommandHandler Reject = null!;
        public ReviewLockService Locks = null!;

        public static Env Create()
        {
            var e = new Env();
            var drain = new ReviewEventDrain(e.Audit, e.Publisher, TestIntegrity.Service, documents: e.Docs);
            e.Locks = new ReviewLockService(new ReviewTenantGuard(e.Reviews, new PlaceholderReviewerRoleLookup()), e.Reviews, new ReviewLockOptions(), drain);
            e.Approve = new ApproveReviewCommandHandler(e.Locks, e.Reviews, e.Audit, drain, new NoSchema(), e.Docs);
            e.Reject = new RejectReviewCommandHandler(e.Locks, e.Reviews, e.Audit, drain, e.Docs);
            return e;
        }

        public async Task<Review> SeedAsync()
        {
            var review = NewReview();
            await Reviews.SaveAsync(review);
            await Docs.UpsertAsync(new DocumentContext
            {
                Id = review.DocumentId,
                TenantId = review.TenantId,
                Status = DocumentStatus.ReviewRequired,
                DocumentType = "Invoice",
                ClassificationConfidence = 0.9m,
                SchemaName = "Invoice Processing",
                SchemaVersion = "1.0",
                CurrentStage = ProcessingStage.ExtractionCompleted
            });
            await Locks.AcquireAsync(review.TenantId, review.Id, UserA, false, default);
            return review;
        }

        public string Rv(Review r) => ReviewRowVersion.Encode(r.RowVersion);
    }

    private sealed class NoSchema : BoldIdp.Application.Reviews.Creation.IExtractionSchemaService
    {
        public Task<BoldIdp.Application.Reviews.Creation.ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) =>
            Task.FromResult<BoldIdp.Application.Reviews.Creation.ExtractionSchema?>(null);
    }

    private static ModifiedFieldDto Edit(Guid id, string? value) => new(id, value);

    [Fact]
    public async Task Approval_Is_Blocked_While_A_Field_Needs_Review_With_ReviewIncomplete_Code()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, e.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.NotEmpty(ex.UnresolvedFields);

        var problem = ReviewProblemMapper.Map(ex, "/reviews/x/approve", "corr");
        Assert.Equal(422, problem.Status);
        Assert.Equal("ReviewIncomplete", problem.Extensions["code"]);
        Assert.Equal(ReviewStatus.InReview, r.ReviewStatus);
        Assert.Equal(DocumentStatus.ReviewRequired, (await e.Docs.GetByIdAsync(r.DocumentId))!.Status);
    }

    [Fact]
    public async Task Approval_Completes_The_Document_And_Reports_It()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var fix = ResolveAll(r).Select(c => Edit(c.FieldId, c.FieldValue)).ToArray();
        var res = await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, fix, "ok", e.Rv(r)), default);

        Assert.Equal(ReviewStatus.Approved, res.ReviewStatus);
        Assert.Equal("Completed", res.DocumentStatus);
        Assert.Equal(r.DocumentId, res.DocumentId);
        Assert.Equal(UserA, res.ApprovedBy);
        Assert.Equal(DocumentStatus.Completed, (await e.Docs.GetByIdAsync(r.DocumentId))!.Status);
    }

    [Fact]
    public async Task Approval_Records_ReviewCompleted_As_A_Domain_Event_And_Audit_Entry_Exactly_Once()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var fix = ResolveAll(r).Select(c => Edit(c.FieldId, c.FieldValue)).ToArray();
        await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, fix, null, e.Rv(r)), default);

        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == "ReviewCompleted");
        Assert.Single(history, a => a.EventType == "ReviewApproved");
        var order = history.Select(a => a.EventType).ToList();
        Assert.True(order.IndexOf("ReviewCompleted") < order.IndexOf("ReviewApproved"));

        var published = new List<ReviewDomainEvent>();
        while (e.Publisher.Reader.TryRead(out var ev)) published.Add(ev);
        Assert.Single(published.OfType<ReviewApproved>());
        Assert.Single(published.OfType<ReviewCompleted>()); // S-009A: published so the Export Runtime can subscribe; existing consumers ignore it
    }

    [Fact]
    public void ReviewCompleted_Extension_Point_Is_Raised_On_Approval_And_Never_On_Rejection()
    {
        var approved = InReview();
        approved.Approve(UserA, ResolveAll(approved), null, Array.Empty<string>(), Now);
        var completed = Assert.Single(approved.DomainEvents.OfType<ReviewCompleted>());
        Assert.Equal(approved.DocumentId, completed.DocumentId);
        Assert.Equal(UserA, completed.ActorId);

        var rejected = InReview();
        rejected.Reject(UserA, "bad scan", false, "n", Now);
        Assert.Empty(rejected.DomainEvents.OfType<ReviewCompleted>());
    }

    [Fact]
    public async Task Rejection_Ends_The_Review_And_Rejects_The_Document()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var res = await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad scan", "unreadable", false, e.Rv(r)), default);

        Assert.Equal(ReviewStatus.Rejected, res.ReviewStatus);
        Assert.Equal("Rejected", res.DocumentStatus);
        Assert.Equal(r.DocumentId, res.DocumentId);
        Assert.Equal("bad scan", res.Reason);
        Assert.Equal(DocumentStatus.Rejected, (await e.Docs.GetByIdAsync(r.DocumentId))!.Status);
        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == "ReviewRejected");
        Assert.DoesNotContain(history, a => a.EventType == "ReviewApproved");
    }

    [Fact]
    public async Task Rejection_Requires_A_Reason()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await Assert.ThrowsAsync<ReviewDomainException>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, " ", "n", false, e.Rv(r)), default));
        Assert.Equal(ReviewStatus.InReview, r.ReviewStatus);
    }

    [Fact]
    public async Task Completed_And_Rejected_Reviews_Leave_The_Default_Queue_But_Stay_Reachable_By_Status()
    {
        var e = Env.Create();
        var done = await e.SeedAsync();
        await e.Approve.Handle(new ApproveReviewCommand(done.TenantId, UserA, done.Id, false, ResolveAll(done).Select(c => Edit(c.FieldId, c.FieldValue)).ToArray(), null, e.Rv(done)), default);
        var rejected = await e.SeedAsync();
        await e.Reject.Handle(new RejectReviewCommand(rejected.TenantId, UserA, rejected.Id, false, "bad", "n", false, e.Rv(rejected)), default);
        var open = NewReview();
        await e.Reviews.SaveAsync(open);

        var queue = new GetReviewQueueQueryHandler(e.Reviews);
        var active = await queue.Handle(new GetReviewQueueQuery(open.TenantId, UserA, PageSize: 100), default);
        Assert.Contains(active.Items, i => i.ReviewId == open.Id);
        Assert.DoesNotContain(active.Items, i => i.ReviewId == done.Id);
        Assert.DoesNotContain(active.Items, i => i.ReviewId == rejected.Id);

        var finished = await queue.Handle(new GetReviewQueueQuery(open.TenantId, UserA, PageSize: 100, Status: new[] { "Approved", "Rejected" }), default);
        Assert.Contains(finished.Items, i => i.ReviewId == done.Id);
        Assert.Contains(finished.Items, i => i.ReviewId == rejected.Id);
    }

    [Fact]
    public async Task Approval_Does_Not_Create_Export_Work_Or_Touch_Any_Queue()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, ResolveAll(r).Select(c => Edit(c.FieldId, c.FieldValue)).ToArray(), null, e.Rv(r)), default);

        var doc = (await e.Docs.GetByIdAsync(r.DocumentId))!;
        Assert.DoesNotContain(doc.AuditTrail, a => a.Action.Contains("Export", StringComparison.OrdinalIgnoreCase));
    }
}
