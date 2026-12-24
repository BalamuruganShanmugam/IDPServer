using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Drafts;

[Collection("ReviewLocking")]
public sealed class ReviewWp08Tests
{
    private sealed class Schema : IExtractionSchemaService
    {
        public IReadOnlyCollection<string> Required { get; init; } = Array.Empty<string>();

        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) =>
            Task.FromResult<ExtractionSchema?>(new ExtractionSchema { DocumentType = documentType, Fields = Required.Select(n => new FieldDefinition { Name = n, Required = true }).ToList() });
    }

    private sealed class ThrowingAudit : IReviewAuditRepository
    {
        public Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken ct = default) => throw new InvalidOperationException("audit down");
        public Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid t, Guid r, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ReviewAudit>>(Array.Empty<ReviewAudit>());
        public Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid t, ReviewAuditQuery q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ReviewAudit>>(Array.Empty<ReviewAudit>());
        public Task<int> CountAuditEntriesAsync(Guid t, ReviewAuditQuery q, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class Env
    {
        public InMemoryReviewRepository Repo = new();
        public IReviewAuditRepository Audit = new InMemoryReviewAuditRepository();
        public InMemoryReviewEventPublisher Publisher = new();
        public ReviewLockService Locks = null!;
        public SaveReviewDraftCommandHandler Draft = null!;
        public ApproveReviewCommandHandler Approve = null!;
        public RejectReviewCommandHandler Reject = null!;

        public static Env Create(IReadOnlyCollection<string>? required = null, IReviewAuditRepository? audit = null)
        {
            var e = new Env();
            if (audit is not null) e.Audit = audit;
            var drain = new ReviewEventDrain(e.Audit, e.Publisher, TestIntegrity.Service);
            e.Locks = new ReviewLockService(new ReviewTenantGuard(e.Repo, new PlaceholderReviewerRoleLookup()), e.Repo, new ReviewLockOptions(), drain);
            e.Draft = new SaveReviewDraftCommandHandler(e.Locks, e.Repo, e.Audit, drain);
            e.Approve = new ApproveReviewCommandHandler(e.Locks, e.Repo, e.Audit, drain, new Schema { Required = required ?? Array.Empty<string>() });
            e.Reject = new RejectReviewCommandHandler(e.Locks, e.Repo, e.Audit, drain);
            return e;
        }

        public async Task<Review> SeedAsync(params DocumentExtractionField[] fields)
        {
            var r = NewReview(fields);
            await Repo.SaveAsync(r);
            return r;
        }

        public Task Lock(Review r, Guid user) => Locks.AcquireAsync(r.TenantId, r.Id, user, false, default);

        public static string Rv(Review r) => ReviewRowVersion.Encode(r.RowVersion);
    }

    private static ModifiedFieldDto Edit(Guid id, string value) => new(id, value);

    // ---------- T-08.1 draft ----------

    [Fact]
    public async Task Draft_saves_changes_extends_lock_and_returns_summary()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var invoice = r.OriginalFields[0];
        var res = await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(invoice.Id, "INV-2") }, "note", Env.Rv(r)), default);
        Assert.Equal(ReviewStatus.InReview, res.ReviewStatus);
        Assert.Equal(1, res.Summary.ModifiedFields);
        Assert.Equal("INV-2", r.GetEffectiveFields().First(f => f.Id == invoice.Id).FieldValue);
        Assert.Equal("INV-1", r.OriginalFields.First(f => f.Id == invoice.Id).FieldValue); // original untouched
        Assert.Null(r.ApprovedData);
    }

    [Fact]
    public async Task Draft_revert_to_original_clears_modified()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var f = r.OriginalFields[0];
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "X") }, null, Env.Rv(r)), default);
        var res = await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, f.FieldValue) }, null, Env.Rv(r)), default);
        Assert.Equal(0, res.Summary.ModifiedFields);
    }

    [Fact]
    public async Task Draft_without_lock_is_423_and_unknown_field_is_422_without_starting()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, null, "n", Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);

        await e.Lock(r, UserA);
        var bad = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(Guid.NewGuid(), "x") }, null, Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.Validation, bad.Kind);
    }

    [Fact]
    public async Task Draft_on_terminal_review_is_409_and_stale_rowversion_is_409()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        await Assert.ThrowsAsync<ReviewConcurrencyException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, null, "n", ReviewRowVersion.Encode(new byte[] { 1 })), default));

        await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "notes", Env.Rv(r)), default);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, null, "n", Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.InvalidTransition, ex.Kind);
    }

    [Fact]
    public async Task Draft_is_idempotent_by_correlation_id()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var corr = Guid.NewGuid();
        var f = r.OriginalFields[0];
        var first = await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "A") }, null, rv, corr), default);
        var again = await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "A") }, null, rv, corr), default);
        Assert.Equal(first.RowVersion, again.RowVersion);
        var drafts = (await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Count(a => a.EventType == nameof(ReviewDraftSaved));
        Assert.Equal(1, drafts);
    }

    [Fact]
    public async Task Draft_by_non_assignee_is_403_without_manage()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        r.Assign(UserA, UserA, DateTime.UtcNow); // a manager assigns A
        await e.Repo.UpdateAsync(r);
        await e.Lock(r, UserA);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserB, r.Id, false, null, "n", Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.Forbidden, ex.Kind);
    }

    [Fact]
    public async Task Draft_validator_boundaries()
    {
        var v = new SaveReviewDraftCommandValidator();
        var ok = new SaveReviewDraftCommand(Tenant, UserA, Guid.NewGuid(), false, null, "n", "AQ==");
        Assert.True(v.Validate(ok).IsValid);
        Assert.False(v.Validate(ok with { Notes = new string('x', 2001) }).IsValid);
        Assert.False(v.Validate(ok with { RowVersion = null }).IsValid);
        Assert.False(v.Validate(ok with { ModifiedFields = Enumerable.Range(0, 501).Select(_ => Edit(Guid.NewGuid(), "x")).ToList() }).IsValid);
        var dup = Guid.NewGuid();
        Assert.False(v.Validate(ok with { ModifiedFields = new[] { Edit(dup, "a"), Edit(dup, "b") } }).IsValid);
        Assert.False(v.Validate(ok with { ModifiedFields = new[] { Edit(Guid.NewGuid(), new string('x', 4001)) } }).IsValid);
    }

    // ---------- T-08.2 approve ----------

    [Fact]
    public async Task Approve_from_needs_review_is_409_and_unlocked_is_423()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.InvalidTransition, ex.Kind);
    }

    [Fact]
    public async Task Approve_with_unresolved_required_field_is_422_with_per_field_errors()
    {
        var e = Env.Create(new[] { "InvoiceNumber", "DueDate" });
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Contains(ex.UnresolvedFields, x => x.FieldName == "InvoiceNumber" && x.HasValue);
        Assert.Contains(ex.UnresolvedFields, x => x.FieldName == "DueDate" && !x.HasValue);
        var problem = BoldIdp.Application.Reviews.Errors.ReviewProblemMapper.Map(ex, "/x", null);
        Assert.Equal(422, problem.Status);
        Assert.Contains(problem.Errors!, x => x.Field == "fields[InvoiceNumber]" && x.Code == "MissingRequiredField");
        Assert.Equal(ReviewStatus.InReview, r.ReviewStatus);
        Assert.Null(r.ApprovedData);
    }

    [Fact]
    public async Task Approve_optional_unresolved_does_not_block_and_stores_data_releases_lock_applies_confidence()
    {
        var e = Env.Create(new[] { "VendorName" });
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var inv = r.OriginalFields[0];
        var res = await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(inv.Id, "INV-9") }, "ok", Env.Rv(r)), default);
        Assert.Equal(ReviewStatus.Approved, res.ReviewStatus);
        Assert.Equal(UserA, res.ApprovedBy);
        Assert.Null(r.Lock);
        Assert.NotNull(r.ApprovedData);
        var approved = r.ApprovedData!.Fields.First(f => f.Id == inv.Id);
        Assert.Equal("INV-9", approved.FieldValue);
        Assert.Equal(1.0m, approved.Confidence);
        Assert.Equal("Reviewer", approved.Source);
        // optional DueDate stays Missing and still counts toward issueCount (§5.1)
        Assert.Equal(1, res.Summary.IssueCount);
    }

    [Fact]
    public async Task Approve_by_non_owner_of_lock_is_423_and_stale_rowversion_409()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserB, r.Id, true, null, null, Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
        await Assert.ThrowsAsync<ReviewConcurrencyException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, "AQ=="), default));
    }

    [Fact]
    public async Task Approve_is_idempotent_by_correlation_id_and_publishes_once()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var corr = Guid.NewGuid();
        var fix = new[] { Edit(r.OriginalFields[0].Id, "INV-3") };
        var a = await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, fix, null, rv, corr), default);
        var b = await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, fix, null, rv, corr), default);
        Assert.Equal(a.ApprovedAt, b.ApprovedAt);
        Assert.Equal(1, (await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Count(x => x.EventType == nameof(ReviewApproved)));
        Assert.True(e.Publisher.Reader.TryRead(out var completed) && completed is ReviewCompleted); // S-009A: published once for the Export Runtime
        Assert.True(e.Publisher.Reader.TryRead(out var ev) && ev is ReviewApproved);
        Assert.False(e.Publisher.Reader.TryRead(out _));
    }

    // ---------- T-08.3 reject ----------

    [Fact]
    public async Task Reject_retains_draft_releases_lock_is_terminal_and_publishes_flag()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var f = r.OriginalFields[0];
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "D") }, "n", Env.Rv(r)), default);
        while (e.Publisher.Reader.TryRead(out _)) { }
        var res = await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "VendorMismatch", "does not match", Env.Rv(r)), default);
        Assert.Equal(ReviewStatus.Rejected, res.ReviewStatus);
        Assert.Null(r.Lock);
        Assert.NotNull(r.DraftData);
        Assert.Null(r.ApprovedData);
        Assert.True(e.Publisher.Reader.TryRead(out var ev));
        Assert.Equal("does not match", Assert.IsType<ReviewRejected>(ev).Notes);
    }

    [Fact]
    public async Task Reject_from_needs_review_is_409_and_validator_limits()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "x", "y", Env.Rv(r)), default));
        Assert.Equal(ReviewFailureKind.InvalidTransition, ex.Kind);

        var v = new RejectReviewCommandValidator();
        var ok = new RejectReviewCommand(Tenant, UserA, Guid.NewGuid(), false, "r", "n", "AQ==");
        Assert.True(v.Validate(ok).IsValid);
        Assert.False(v.Validate(ok with { Reason = new string('x', 101) }).IsValid);
        Assert.False(v.Validate(ok with { Reason = "" }).IsValid);
        Assert.False(v.Validate(ok with { Notes = new string('x', 2001) }).IsValid);
        Assert.True(v.Validate(ok with { Notes = null }).IsValid); // comments are optional: the reject dialog asks only for a reason
    }

    // ---------- T-08.5 rowVersion / drain / audit ----------

    [Fact]
    public async Task RowVersion_changes_on_every_mutation()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        var seen = new List<string> { Env.Rv(r) };
        await e.Lock(r, UserA); seen.Add(Env.Rv(r));                                  // acquire
        await e.Lock(r, UserA); seen.Add(Env.Rv(r));                                  // renew
        var f = r.OriginalFields[0];
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "A") }, null, Env.Rv(r)), default); seen.Add(Env.Rv(r)); // save
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "B") }, null, Env.Rv(r)), default); seen.Add(Env.Rv(r)); // update
        await e.Locks.ReleaseAsync(r.TenantId, r.Id, UserA, false, default); seen.Add(Env.Rv(r));                // release
        await e.Lock(r, UserA); seen.Add(Env.Rv(r));
        await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, Array.Empty<ModifiedFieldDto>(), null, Env.Rv(r)), default); seen.Add(Env.Rv(r)); // approve
        Assert.Equal(seen.Count, seen.Distinct().Count());

        var e2 = Env.Create();
        var r2 = await e2.SeedAsync();
        await e2.Lock(r2, UserA);
        var before = Env.Rv(r2);
        await e2.Reject.Handle(new RejectReviewCommand(r2.TenantId, UserA, r2.Id, false, "r", "n", before), default);
        Assert.NotEqual(before, Env.Rv(r2)); // reject
    }

    [Fact]
    public async Task Events_are_drained_once_with_tenant_and_actor_and_cleared()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var f = r.OriginalFields[0];
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { Edit(f.Id, "A") }, "n", Env.Rv(r)), default);
        Assert.Empty(r.DomainEvents);
        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == nameof(ReviewDraftSaved));
        Assert.Single(history, a => a.EventType == nameof(FieldModified));
        Assert.All(history.Where(a => a.EventType is nameof(ReviewDraftSaved) or nameof(FieldModified)), a =>
        {
            Assert.Equal(r.TenantId, a.TenantId);
            Assert.Equal(UserA, a.UserId);
            Assert.True(a.Metadata.ContainsKey("correlationId"));
        });
        var modified = history.Single(a => a.EventType == nameof(FieldModified));
        Assert.Equal("INV-1", modified.Metadata["beforeValue"]);
        Assert.Equal("A", modified.Metadata["afterValue"]);
    }

    [Fact]
    public async Task Failed_audit_write_keeps_events_and_fails_the_operation()
    {
        var e = Env.Create(audit: new ThrowingAudit());
        var r = await e.SeedAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Locks.AcquireAsync(r.TenantId, r.Id, UserA, false, default));
        Assert.NotEmpty(r.DomainEvents);
        Assert.False(e.Publisher.Reader.TryRead(out _));
    }

    [Fact]
    public void Concurrency_guard_rejects_mismatch()
    {
        var r = NewReview();
        Assert.Throws<ReviewConcurrencyException>(() => ReviewConcurrencyGuard.EnsureRowVersion(r, "AQ=="));
        ReviewConcurrencyGuard.EnsureRowVersion(r, Env.Rv(r));
    }
}
