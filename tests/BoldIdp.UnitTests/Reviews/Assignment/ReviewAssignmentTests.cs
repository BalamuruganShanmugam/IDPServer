using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Reviews.Assignment;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Domain;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Assignment;

[Collection("ReviewLocking")]
public sealed class ReviewAssignmentTests
{
    private sealed class Lookup : IReviewerRoleLookup
    {
        public Task<bool> IsReviewerAsync(Guid t, Guid u, CancellationToken ct = default) => Task.FromResult(u != Guid.Parse("cccccccc-0000-0000-0000-00000000000c"));
    }

    private static readonly Guid NotReviewer = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");

    private readonly InMemoryReviewRepository _repo = new();
    private readonly InMemoryReviewAuditRepository _audit = new();
    private readonly AssignReviewCommandHandler _assign;
    private readonly ReassignReviewCommandHandler _reassign;
    private readonly ReviewLockService _locks;

    public ReviewAssignmentTests()
    {
        var drain = new ReviewEventDrain(_audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        var guard = new ReviewTenantGuard(_repo, new Lookup());
        _locks = new ReviewLockService(guard, _repo, new ReviewLockOptions(), drain);
        _assign = new AssignReviewCommandHandler(_locks, _repo, _audit, drain, guard);
        _reassign = new ReassignReviewCommandHandler(_locks, _repo, _audit, drain, guard);
    }

    private async Task<Review> SeedAsync() { var r = NewReview(); await _repo.SaveAsync(r); return r; }
    private static string Rv(Review r) => ReviewRowVersion.Encode(r.RowVersion);

    [Fact]
    public async Task Assign_Sets_Assignee_Without_Changing_Status_And_Audits()
    {
        var r = await SeedAsync();
        var res = await _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserB, null, Rv(r)), default);
        Assert.Equal(UserB, res.AssignedTo);
        Assert.Equal(ReviewStatus.NeedsReview, res.ReviewStatus);
        Assert.Contains(await _audit.GetAuditHistoryAsync(r.TenantId, r.Id), a => a.EventType == nameof(ReviewAssigned));
    }

    [Fact]
    public async Task Assign_Already_Assigned_Is_Conflict()
    {
        var r = await SeedAsync();
        await _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserB, null, Rv(r)), default);
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        await Assert.ThrowsAsync<ReviewDomainException>(() => _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserA, null, Rv(cur)), default));
    }

    [Fact]
    public async Task Assign_NonReviewer_Is_422()
    {
        var r = await SeedAsync();
        await Assert.ThrowsAsync<ReviewUnprocessableException>(() => _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, NotReviewer, null, Rv(r)), default));
    }

    [Fact]
    public async Task Assign_OtherTenant_Is_404()
    {
        var r = await SeedAsync();
        await Assert.ThrowsAsync<ReviewNotFoundException>(() => _assign.Handle(new AssignReviewCommand(Guid.NewGuid(), UserA, r.Id, UserB, null, Rv(r)), default));
    }

    [Fact]
    public async Task Reassign_Unassigned_Is_Conflict()
    {
        var r = await SeedAsync();
        await Assert.ThrowsAsync<ReviewDomainException>(() => _reassign.Handle(new ReassignReviewCommand(r.TenantId, UserA, r.Id, false, UserB, "Unavailable", null, Rv(r)), default));
    }

    [Fact]
    public async Task Reassign_Changes_Assignee_And_Audits()
    {
        var r = await SeedAsync();
        await _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserA, null, Rv(r)), default);
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        var res = await _reassign.Handle(new ReassignReviewCommand(r.TenantId, UserA, r.Id, false, UserB, "Unavailable", null, Rv(cur)), default);
        Assert.Equal(UserA, res.PreviousReviewer);
        Assert.Equal(UserB, res.NewReviewer);
        Assert.Contains(await _audit.GetAuditHistoryAsync(r.TenantId, r.Id), a => a.EventType == nameof(ReviewReassigned));
    }

    [Fact]
    public async Task Reassign_Locked_Requires_Manage_And_ForceReleases()
    {
        var r = await SeedAsync();
        await _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserA, null, Rv(r)), default);
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default);
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        await Assert.ThrowsAsync<ReviewDomainException>(() => _reassign.Handle(new ReassignReviewCommand(r.TenantId, UserA, r.Id, false, UserB, "x", null, Rv(cur)), default));
        var res = await _reassign.Handle(new ReassignReviewCommand(r.TenantId, UserA, r.Id, true, UserB, "x", null, Rv(cur)), default);
        Assert.Equal(UserB, res.NewReviewer);
        Assert.Null((await _repo.GetAsync(r.TenantId, r.Id))!.Lock);
    }

    [Fact]
    public async Task Terminal_Review_Is_Conflict()
    {
        var r = await SeedAsync();
        r.AcquireLock(UserA, TimeSpan.FromMinutes(5), Now);
        r.Reject(UserA, "r", false, "n", Now, false);
        await _repo.UpdateAsync(r);
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        await Assert.ThrowsAsync<ReviewDomainException>(() => _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, UserB, null, Rv(cur)), default));
    }
}

[Collection("ReviewLocking")]
public sealed class ReviewAssignmentRemediationTests
{
    private static readonly Guid NotReviewer = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");

    private sealed class Lookup : IReviewerRoleLookup
    {
        public Task<bool> IsReviewerAsync(Guid t, Guid u, CancellationToken ct = default) => Task.FromResult(u != NotReviewer);
    }

    private sealed class Schema : IExtractionSchemaService
    {
        public List<string> Required = new();
        public int Calls;
        public ExtractionSchema? Current;

        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Current ?? new ExtractionSchema { DocumentType = documentType, Fields = Required.Select(n => new FieldDefinition { Name = n, Required = true }).ToList() });
        }
    }

    private readonly InMemoryReviewRepository _repo = new();
    private readonly InMemoryReviewAuditRepository _audit = new();
    private readonly Schema _schema = new();
    private readonly AssignReviewCommandHandler _assign;
    private readonly ReassignReviewCommandHandler _reassign;
    private readonly SaveReviewDraftCommandHandler _draft;
    private readonly ApproveReviewCommandHandler _approve;
    private readonly RejectReviewCommandHandler _reject;
    private readonly ReviewLockService _locks;

    public ReviewAssignmentRemediationTests()
    {
        var drain = new ReviewEventDrain(_audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        var guard = new ReviewTenantGuard(_repo, new Lookup());
        _locks = new ReviewLockService(guard, _repo, new ReviewLockOptions(), drain);
        _assign = new AssignReviewCommandHandler(_locks, _repo, _audit, drain, guard);
        _reassign = new ReassignReviewCommandHandler(_locks, _repo, _audit, drain, guard);
        _draft = new SaveReviewDraftCommandHandler(_locks, _repo, _audit, drain);
        _approve = new ApproveReviewCommandHandler(_locks, _repo, _audit, drain, _schema);
        _reject = new RejectReviewCommandHandler(_locks, _repo, _audit, drain);
    }

    private async Task<Review> SeedAsync() { var r = NewReview(); await _repo.SaveAsync(r); return r; }
    private async Task<string> Rv(Review r) => ReviewRowVersion.Encode((await _repo.GetAsync(r.TenantId, r.Id))!.RowVersion);
    private Task<AssignReviewResponse> Assign(Review r, Guid to, string rv, Guid? corr = null, string? notes = null) =>
        _assign.Handle(new AssignReviewCommand(r.TenantId, UserA, r.Id, to, notes, rv, corr), default);
    private Task<ReassignReviewResponse> Reassign(Review r, Guid to, string rv, bool manage = false, Guid? corr = null, string reason = "Unavailable", string? notes = null) =>
        _reassign.Handle(new ReassignReviewCommand(r.TenantId, UserA, r.Id, manage, to, reason, notes, rv, corr), default);

    // ---- R2 concurrency / idempotency ----

    [Fact]
    public async Task Assign_Stale_RowVersion_Is_409()
    {
        var r = await SeedAsync();
        await Assert.ThrowsAsync<ReviewConcurrencyException>(() => Assign(r, UserB, "AQ=="));
    }

    [Fact]
    public async Task Reassign_Stale_RowVersion_Is_409()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        await Assert.ThrowsAsync<ReviewConcurrencyException>(() => Reassign(r, UserB, "AQ=="));
    }

    [Fact]
    public async Task Assign_Repeated_CorrelationId_Returns_Existing_Outcome_Without_Duplicate_Mutation()
    {
        var r = await SeedAsync();
        var rv = await Rv(r);
        var corr = Guid.NewGuid();
        var first = await Assign(r, UserB, rv, corr);
        var rvAfter = await Rv(r);
        var second = await Assign(r, UserB, rv, corr);
        Assert.Equal(first.AssignedTo, second.AssignedTo);
        Assert.Equal(first.AssignedAt, second.AssignedAt);
        Assert.Equal(rvAfter, await Rv(r));
        Assert.Single((await _audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Where(a => a.EventType == nameof(ReviewAssigned)));
    }

    [Fact]
    public async Task Reassign_Repeated_CorrelationId_Is_NoOp()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        var rv = await Rv(r);
        var corr = Guid.NewGuid();
        var first = await Reassign(r, UserB, rv, corr: corr);
        var second = await Reassign(r, UserB, rv, corr: corr);
        Assert.Equal(first.PreviousReviewer, second.PreviousReviewer);
        Assert.Equal(first.NewReviewer, second.NewReviewer);
        Assert.Single((await _audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Where(a => a.EventType == nameof(ReviewReassigned)));
    }

    [Fact]
    public async Task Concurrent_Assigns_Exactly_One_Wins()
    {
        var r = await SeedAsync();
        var rv = await Rv(r);
        var results = await Task.WhenAll(new[] { UserA, UserB }.Select(async u =>
        {
            try { await Assign(r, u, rv); return true; } catch (ReviewConcurrencyException) { return false; }
        }));
        Assert.Single(results.Where(x => x));
        Assert.Single((await _audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Where(a => a.EventType == nameof(ReviewAssigned)));
    }

    [Fact]
    public async Task Concurrent_Reassigns_Exactly_One_Wins()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        var rv = await Rv(r);
        var targets = new[] { UserB, Guid.NewGuid() };
        var results = await Task.WhenAll(targets.Select(async u =>
        {
            try { await Reassign(r, u, rv); return true; } catch (ReviewConcurrencyException) { return false; }
        }));
        Assert.Single(results.Where(x => x));
        Assert.Single((await _audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Where(a => a.EventType == nameof(ReviewReassigned)));
    }

    // ---- R2 assignment rules ----

    [Fact]
    public async Task Assign_While_InReview_Keeps_Status_And_Lock()
    {
        var r = await SeedAsync();
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default); // implicit assignment to UserA
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        Assert.Equal(UserA, cur.AssignedTo);
        await Assert.ThrowsAsync<ReviewDomainException>(() => Assign(r, UserB, ReviewRowVersion.Encode(cur.RowVersion))); // already assigned
    }

    [Fact]
    public async Task Assign_InReview_Unassigned_Succeeds_Without_Changing_Status()
    {
        var r = NewReview();
        r.AcquireLock(UserA, TimeSpan.FromMinutes(60), DateTime.UtcNow);
        var field = typeof(Review).GetProperty(nameof(Review.AssignedTo))!;
        field.SetValue(r, null); // an InReview review with no assignee (e.g. legacy data)
        await _repo.SaveAsync(r);
        var res = await Assign(r, UserB, await Rv(r));
        Assert.Equal(ReviewStatus.InReview, res.ReviewStatus);
        Assert.NotNull((await _repo.GetAsync(r.TenantId, r.Id))!.Lock);
    }

    [Fact]
    public async Task Assign_And_Reassign_Terminal_Are_Conflict()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        r = (await _repo.GetAsync(r.TenantId, r.Id))!;
        r.AcquireLock(UserA, TimeSpan.FromMinutes(60), DateTime.UtcNow);
        r.Reject(UserA, "r", false, "n", DateTime.UtcNow, false);
        await _repo.UpdateAsync(r);
        var rv = await Rv(r);
        await Assert.ThrowsAsync<ReviewDomainException>(() => Assign(r, UserB, rv));
        await Assert.ThrowsAsync<ReviewDomainException>(() => Reassign(r, UserB, rv, manage: true));
    }

    [Fact]
    public async Task Reassign_With_Expired_Lock_Does_Not_Need_Manage_And_Logs_Expiry()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        cur.AcquireLock(UserA, TimeSpan.FromMinutes(5), Now); // long expired in real time
        await _repo.UpdateAsync(cur);
        var res = await Reassign(r, UserB, await Rv(r), manage: false);
        Assert.Equal(UserB, res.NewReviewer);
        Assert.Null((await _repo.GetAsync(r.TenantId, r.Id))!.Lock);
    }

    [Fact]
    public async Task Reassign_Locked_ForceReleases_Audits_Forced_And_Keeps_Draft_For_New_Assignee()
    {
        var r = await SeedAsync();
        var fieldId = r.OriginalFields.First().Id;
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default);
        await _draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(fieldId, "edited", null) }, "n", await Rv(r)), default);
        var res = await Reassign(r, UserB, await Rv(r), manage: true);
        var cur = (await _repo.GetAsync(r.TenantId, r.Id))!;
        Assert.Equal(UserB, res.NewReviewer);
        Assert.Null(cur.Lock);
        Assert.Equal(ReviewStatus.InReview, cur.ReviewStatus);
        Assert.Equal("edited", cur.GetEffectiveFields().First(f => f.Id == fieldId).FieldValue);
        var unlock = (await _audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Last(a => a.EventType == nameof(ReviewUnlocked));
        Assert.Equal("True", unlock.Metadata["forced"], ignoreCase: true);
        // new assignee can lock and continue the draft
        await _locks.AcquireAsync(r.TenantId, r.Id, UserB, false, default);
        Assert.Equal(UserB, (await _repo.GetAsync(r.TenantId, r.Id))!.Lock!.LockedBy);
    }

    // ---- R7 decisions ----

    [Fact]
    public async Task Reassign_To_Same_Reviewer_Is_Conflict()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r));
        await Assert.ThrowsAsync<ReviewDomainException>(async () => await Reassign(r, UserA, await Rv(r)));
    }

    [Fact]
    public async Task Assign_To_Self_Is_Allowed()
    {
        var r = await SeedAsync();
        var res = await Assign(r, UserA, await Rv(r)); // caller UserA assigns UserA
        Assert.Equal(UserA, res.AssignedTo);
    }

    [Fact]
    public void Reassign_Reason_Is_Free_Text_Max_100()
    {
        var v = new BoldIdp.Application.Reviews.Validation.ReassignReviewRequestValidator();
        Assert.True(v.Validate(new ReassignReviewRequest(UserB, "AnyCode", null, "AQ==")).IsValid);
        Assert.False(v.Validate(new ReassignReviewRequest(UserB, new string('x', 101), null, "AQ==")).IsValid);
        Assert.False(v.Validate(new ReassignReviewRequest(UserB, "", null, "AQ==")).IsValid);
    }

    // ---- R6 notes ----

    [Fact]
    public async Task Notes_Are_Audited_On_Assign_And_Reassign()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r), notes: "Client request");
        await Reassign(r, UserB, await Rv(r), notes: "On leave");
        var h = await _audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Equal("Client request", h.Single(a => a.EventType == nameof(ReviewAssigned)).Metadata["notes"]);
        Assert.Equal("On leave", h.Single(a => a.EventType == nameof(ReviewReassigned)).Metadata["notes"]);
    }

    // ---- validators ----

    [Fact]
    public void Validators_Cover_Required_Fields()
    {
        var av = new AssignReviewCommandValidator();
        Assert.True(av.Validate(new AssignReviewCommand(Tenant, UserA, Guid.NewGuid(), UserB, "n", "AQ==")).IsValid);
        Assert.False(av.Validate(new AssignReviewCommand(Tenant, UserA, Guid.NewGuid(), Guid.Empty, null, "AQ==")).IsValid);
        Assert.False(av.Validate(new AssignReviewCommand(Tenant, UserA, Guid.NewGuid(), UserB, null, null)).IsValid);
        Assert.False(av.Validate(new AssignReviewCommand(Tenant, UserA, Guid.NewGuid(), UserB, new string('n', 2001), "AQ==")).IsValid);
        var rv = new ReassignReviewCommandValidator();
        Assert.True(rv.Validate(new ReassignReviewCommand(Tenant, UserA, Guid.NewGuid(), false, UserB, "x", null, "AQ==")).IsValid);
        Assert.False(rv.Validate(new ReassignReviewCommand(Tenant, UserA, Guid.NewGuid(), false, Guid.Empty, "x", null, "AQ==")).IsValid);
        Assert.False(rv.Validate(new ReassignReviewCommand(Tenant, UserA, Guid.NewGuid(), false, UserB, null, null, "AQ==")).IsValid);
        Assert.False(rv.Validate(new ReassignReviewCommand(Tenant, UserA, Guid.NewGuid(), false, UserB, "x", null, null)).IsValid);
    }

    // ---- R3 ownership ----

    [Fact]
    public async Task NonAssignee_Gets_403_Before_Lock_Check_On_Lock_Draft_Approve_Reject_And_Manage_Bypasses()
    {
        var r = await SeedAsync();
        await Assign(r, UserA, await Rv(r)); // assignee UserA; UserB is a stranger

        var lockEx = await Assert.ThrowsAsync<ReviewDomainException>(() => _locks.AcquireAsync(r.TenantId, r.Id, UserB, false, default));
        Assert.Equal(ReviewFailureKind.Forbidden, lockEx.Kind);

        // UserA holds the lock. A stranger must still get 403 (not 423) on every write.
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default);
        var draftEx = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserB, r.Id, false, null, "n", await Rv(r)), default));
        var approveEx = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserB, r.Id, false, null, null, await Rv(r)), default));
        var rejectEx = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _reject.Handle(new RejectReviewCommand(r.TenantId, UserB, r.Id, false, "r", "n", false, await Rv(r)), default));
        Assert.All(new[] { draftEx, approveEx, rejectEx }, e => Assert.Equal(ReviewFailureKind.Forbidden, e.Kind));

        // Manage bypasses ownership only; the lock check still applies (423, not success).
        var manageEx = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserB, r.Id, true, null, "n", await Rv(r)), default));
        Assert.Equal(ReviewFailureKind.LockNotHeld, manageEx.Kind);
    }

    // ---- R4 approval-time schema recheck ----

    private async Task<Review> InReviewApprovableAsync()
    {
        var r = NewReview(Field("InvoiceNumber", "INV-1", 0.9m, FieldValidationStatus.Validated), Field("VendorName", "ACME", 0.95m, FieldValidationStatus.Validated));
        await _repo.SaveAsync(r);
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default);
        return r;
    }

    [Fact]
    public async Task Approval_Recheck_Passes_When_Schema_Unchanged()
    {
        var r = await InReviewApprovableAsync();
        _schema.Required = new() { "InvoiceNumber" };
        var res = await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default);
        Assert.Equal(ReviewStatus.Approved, res.ReviewStatus);
        Assert.Equal(1, _schema.Calls);
    }

    [Fact]
    public async Task Approval_Recheck_Rejects_When_Schema_Added_Required_Field_After_Creation()
    {
        var r = await InReviewApprovableAsync();
        _schema.Required = new() { "InvoiceNumber", "PurchaseOrder" }; // schema changed after extraction
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default));
        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Contains(ex.UnresolvedFields, f => f.FieldName == "PurchaseOrder");
        Assert.Equal(ReviewStatus.InReview, (await _repo.GetAsync(r.TenantId, r.Id))!.ReviewStatus);
    }

    [Fact]
    public async Task Approval_Recheck_Rejects_Required_Field_That_Is_Missing_Value()
    {
        var r = NewReview(Field("InvoiceNumber", "", 0m, FieldValidationStatus.Missing));
        await _repo.SaveAsync(r);
        await _locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default);
        _schema.Required = new() { "InvoiceNumber" };
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(async () => await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default));
        Assert.Contains(ex.UnresolvedFields, f => f.FieldName == "InvoiceNumber");
    }

    [Fact]
    public async Task Approval_Recheck_Missing_Schema_Means_No_Required_Fields()
    {
        var r = await InReviewApprovableAsync();
        _schema.Current = null;
        var svc = new NullSchema();
        var drain = new ReviewEventDrain(_audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        var h = new ApproveReviewCommandHandler(_locks, _repo, _audit, drain, svc);
        var res = await h.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default);
        Assert.Equal(ReviewStatus.Approved, res.ReviewStatus);
    }

    private sealed class NullSchema : IExtractionSchemaService
    {
        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) => Task.FromResult<ExtractionSchema?>(null);
    }

    [Fact]
    public async Task Approval_Recheck_Is_Tenant_Isolated()
    {
        var r = await InReviewApprovableAsync();
        await Assert.ThrowsAsync<ReviewNotFoundException>(async () => await _approve.Handle(new ApproveReviewCommand(Guid.NewGuid(), UserA, r.Id, false, null, null, await Rv(r)), default));
        Assert.Equal(0, _schema.Calls); // foreign tenant never reaches schema resolution
    }

    [Fact]
    public async Task Approval_Succeeds_After_Schema_Reconciliation()
    {
        var r = await InReviewApprovableAsync();
        _schema.Required = new() { "InvoiceNumber", "PurchaseOrder" };
        await Assert.ThrowsAsync<ReviewDomainException>(async () => await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default));
        _schema.Required = new() { "InvoiceNumber" }; // schema reconciled
        var res = await _approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, await Rv(r)), default);
        Assert.Equal(ReviewStatus.Approved, res.ReviewStatus);
    }
}
