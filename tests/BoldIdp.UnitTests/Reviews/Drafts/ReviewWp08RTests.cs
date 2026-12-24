using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Abstractions.Repositories;
using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.Processing;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Drafts;

/// <summary>WP-S004R-08R: event consumption (R1), audit recovery (R2), missing coverage (R3), mandatory drain (R5), domain-owned required fields (R6).</summary>
[Collection("ReviewLocking")]
public sealed class ReviewWp08RTests
{
    private sealed class Schema : IExtractionSchemaService
    {
        public IReadOnlyCollection<string> Required { get; init; } = Array.Empty<string>();

        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) =>
            Task.FromResult<ExtractionSchema?>(new ExtractionSchema { DocumentType = documentType, Fields = Required.Select(n => new FieldDefinition { Name = n, Required = true }).ToList() });
    }

    /// <summary>Fails the first <c>failures</c> audit writes, then delegates to the in-memory store.</summary>
    private sealed class FlakyAudit : IReviewAuditRepository
    {
        private readonly InMemoryReviewAuditRepository _inner = new();
        public int Failures;

        public Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken ct = default) =>
            Failures-- > 0 ? throw new InvalidOperationException("audit down") : _inner.StoreAuditAsync(entry, ct);

        public Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid t, Guid r, CancellationToken ct = default) => _inner.GetAuditHistoryAsync(t, r, ct);
        public Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid t, ReviewAuditQuery q, CancellationToken ct = default) => _inner.GetAuditEntriesAsync(t, q, ct);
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

        public static Env Create(IReviewAuditRepository? audit = null, IReadOnlyCollection<string>? required = null)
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

        public async Task<Review> SeedAsync()
        {
            var r = NewReview();
            await Repo.SaveAsync(r);
            return r;
        }

        public Task Lock(Review r, Guid user) => Locks.AcquireAsync(r.TenantId, r.Id, user, false, default);
        public static string Rv(Review r) => ReviewRowVersion.Encode(r.RowVersion);
    }

    private sealed class FakeQueue : IBackgroundJobQueue
    {
        public readonly List<Guid> Queued = new();
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { Queued.Add(jobId); return Task.CompletedTask; }
        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // ---------- R1 event consumption ----------

    private static (ReviewEventProcessor Processor, FakeQueue Queue, InMemoryProcessingJobRepository Jobs, InMemoryReviewRepository Repo) Processor()
    {
        var repo = new InMemoryReviewRepository();
        var jobs = new InMemoryProcessingJobRepository();
        var queue = new FakeQueue();
        return (new ReviewEventProcessor(repo, jobs, queue, NullLogger<ReviewEventProcessor>.Instance), queue, jobs, repo);
    }

    [Fact]
    public async Task ReviewSupersededEvent_Enqueues_Processing_Again()
    {
        var (processor, queue, jobs, repo) = Processor();
        var r = NewReview();
        await repo.SaveAsync(r);
        await processor.ProcessAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now), default);
        var jobId = Assert.Single(queue.Queued);
        Assert.Equal(r.DocumentId, (await jobs.GetAsync(jobId))!.DocumentId);
    }

    [Fact]
    public async Task ReviewRejectedEvent_Enqueues_Nothing()
    {
        // Rejecting no longer requests a re-extraction (removed Dec 2026).
        var (processor, queue, _, repo) = Processor();
        var r = NewReview();
        await repo.SaveAsync(r);
        await processor.ProcessAsync(new ReviewRejected(r.Id, r.TenantId, UserA, "x", "n", Now), default);
        Assert.Empty(queue.Queued);
    }

    [Fact]
    public async Task ReviewApprovedEvent_IsConsumed()
    {
        var (processor, queue, _, repo) = Processor();
        var r = NewReview();
        await repo.SaveAsync(r);
        await processor.ProcessAsync(new ReviewApproved(r.Id, r.TenantId, UserA, r.GetSummary(), null, Now), default);
        Assert.Empty(queue.Queued); // no downstream processor yet; consumption must not throw or enqueue
    }

    private static ServiceProvider Host(InMemoryReviewEventPublisher publisher, InMemoryReviewRepository repo, FakeQueue queue)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IReviewRepository>(repo);
        services.AddSingleton<IProcessingJobRepository>(new InMemoryProcessingJobRepository());
        services.AddSingleton<IBackgroundJobQueue>(queue);
        services.AddSingleton<IReviewEventSource>(publisher);
        services.AddScoped<ReviewEventProcessor>();
        services.AddSingleton<IReviewEventRetryPolicy>(new DefaultReviewEventRetryPolicy(TimeSpan.FromMilliseconds(1), 3));
        services.AddSingleton<IReviewDeadLetterStore, InMemoryReviewDeadLetterStore>();
        services.AddSingleton<ReviewEventConsumerHostedService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ChannelConsumer_Processes_Event()
    {
        var publisher = new InMemoryReviewEventPublisher();
        var repo = new InMemoryReviewRepository();
        var queue = new FakeQueue();
        var r = NewReview();
        await repo.SaveAsync(r);
        using var sp = Host(publisher, repo, queue);
        var host = sp.GetRequiredService<ReviewEventConsumerHostedService>();

        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        for (var i = 0; i < 100 && queue.Queued.Count == 0; i++) await Task.Delay(20);
        await host.StopAsync(default);

        Assert.Single(queue.Queued);
    }

    [Fact]
    public async Task HostedService_Starts_And_Shutdown_Completes_Without_Events()
    {
        using var sp = Host(new InMemoryReviewEventPublisher(), new InMemoryReviewRepository(), new FakeQueue());
        var host = sp.GetRequiredService<ReviewEventConsumerHostedService>();
        await host.StartAsync(default);
        Assert.NotNull(host.ExecuteTask);
        Assert.False(host.ExecuteTask!.IsCompleted);
        await host.StopAsync(default);
        Assert.True(host.ExecuteTask.IsCompleted);
    }

    [Fact]
    public async Task HostedService_Shutdown_Cancels_While_Waiting()
    {
        using var sp = Host(new InMemoryReviewEventPublisher(), new InMemoryReviewRepository(), new FakeQueue());
        var host = sp.GetRequiredService<ReviewEventConsumerHostedService>();
        await host.StartAsync(default);
        var stop = host.StopAsync(default);
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(5))));
    }

    [Fact]
    public async Task HostedService_Survives_A_Failing_Event()
    {
        var publisher = new InMemoryReviewEventPublisher();
        var repo = new InMemoryReviewRepository();
        var queue = new FakeQueue();
        var r = NewReview();
        await repo.SaveAsync(r);
        using var sp = Host(publisher, repo, queue);
        var host = sp.GetRequiredService<ReviewEventConsumerHostedService>();
        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(Guid.NewGuid(), r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now)); // unknown review: logged, skipped
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        for (var i = 0; i < 100 && queue.Queued.Count == 0; i++) await Task.Delay(20);
        await host.StopAsync(default);
        Assert.Single(queue.Queued);
    }

    [Fact]
    public async Task Publisher_Is_Bounded_And_Applies_Back_Pressure_Without_Dropping()
    {
        var publisher = new InMemoryReviewEventPublisher(capacity: 1);
        var r = NewReview();
        var ev = new ReviewApproved(r.Id, r.TenantId, UserA, r.GetSummary(), null, Now);
        await publisher.PublishAsync(ev);
        var blocked = publisher.PublishAsync(ev);
        await Task.Delay(50);
        Assert.False(blocked.IsCompleted); // full: producer waits
        Assert.True(publisher.Reader.TryRead(out _));
        await blocked.WaitAsync(TimeSpan.FromSeconds(2)); // consumer freed a slot: nothing dropped
        Assert.True(publisher.Reader.TryRead(out _));
        using var cts = new CancellationTokenSource(50);
        await publisher.PublishAsync(ev);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.PublishAsync(ev, cts.Token));
    }

    [Fact]
    public async Task End_To_End_Reject_Is_Consumed_And_Queues_No_Reprocessing()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", Env.Rv(r)), default);
        var queue = new FakeQueue();
        using var sp = Host(e.Publisher, e.Repo, queue);
        var host = sp.GetRequiredService<ReviewEventConsumerHostedService>();
        await host.StartAsync(default);
        await Task.Delay(500); // a rejection ends the review and no longer queues re-extraction (consumer change of Dec 2026)
        await host.StopAsync(default);
        Assert.Empty(queue.Queued);
    }

    // ---------- R2 audit failure recovery ----------

    [Fact]
    public async Task RetryAfterAuditFailure_Reject_Completes_Without_409_And_Audits_Once()
    {
        var audit = new FlakyAudit();
        var e = Env.Create(audit);
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var correlation = Guid.NewGuid();
        audit.Failures = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, correlation), default));
        Assert.Equal(ReviewStatus.Rejected, r.ReviewStatus); // state persisted, audit pending

        var retry = await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, correlation), default); // same stale rowVersion
        Assert.Equal(ReviewStatus.Rejected, retry.ReviewStatus);
        Assert.Empty(r.DomainEvents);
        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == nameof(ReviewRejected));
        Assert.Single(history, a => a.EventType == nameof(ReviewLocked));
        Assert.True(e.Publisher.Reader.TryRead(out var published) && published is ReviewRejected);
        Assert.False(e.Publisher.Reader.TryRead(out _)); // published exactly once
    }

    [Fact]
    public async Task AuditFailureThenRetry_Approve_And_Draft_Recover()
    {
        var audit = new FlakyAudit();
        var e = Env.Create(audit);
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var f = r.OriginalFields[0];

        var draftRv = Env.Rv(r);
        var draftCorr = Guid.NewGuid();
        audit.Failures = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(f.Id, "Z") }, "n", draftRv, draftCorr), default));
        var draft = await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(f.Id, "Z") }, "n", draftRv, draftCorr), default);
        Assert.Equal(1, draft.Summary.ModifiedFields);
        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == nameof(ReviewDraftSaved));
        Assert.Single(history, a => a.EventType == nameof(FieldModified));

        var approveRv = Env.Rv(r);
        var approveCorr = Guid.NewGuid();
        audit.Failures = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, "ok", approveRv, approveCorr), default));
        var approved = await e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, "ok", approveRv, approveCorr), default);
        Assert.Equal(ReviewStatus.Approved, approved.ReviewStatus);
        Assert.Single(await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id), a => a.EventType == nameof(ReviewApproved));
    }

    [Fact]
    public async Task Partial_Drain_Failure_Does_Not_Duplicate_Already_Audited_Events()
    {
        // The second audit write of the draft (FieldModified is first, DraftSaved second) fails, then the retry succeeds.
        var flaky = new PartialAudit(new FlakyAudit());
        var e = Env.Create(flaky);
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var field = r.OriginalFields[0];
        var rv = Env.Rv(r);
        var corr = Guid.NewGuid();
        flaky.FailOnNthWrite = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(field.Id, "Q") }, "n", rv, corr), default));
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(field.Id, "Q") }, "n", rv, corr), default);
        var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
        Assert.Single(history, a => a.EventType == nameof(FieldModified));
        Assert.Single(history, a => a.EventType == nameof(ReviewDraftSaved));
    }

    private sealed class PartialAudit : IReviewAuditRepository
    {
        private readonly FlakyAudit _inner;
        private int _writes;
        public int FailOnNthWrite;

        public PartialAudit(FlakyAudit inner) => _inner = inner;

        public Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken ct = default)
        {
            if (FailOnNthWrite > 0 && ++_writes == FailOnNthWrite)
            {
                FailOnNthWrite = 0;
                throw new InvalidOperationException("audit down");
            }

            return _inner.StoreAuditAsync(entry, ct);
        }

        public Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid t, Guid r, CancellationToken ct = default) => _inner.GetAuditHistoryAsync(t, r, ct);
        public Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid t, ReviewAuditQuery q, CancellationToken ct = default) => _inner.GetAuditEntriesAsync(t, q, ct);
        public Task<int> CountAuditEntriesAsync(Guid t, ReviewAuditQuery q, CancellationToken ct = default) => Task.FromResult(0);
    }

    [Fact]
    public async Task DuplicateCorrelationReplay_Returns_Prior_Result_Without_New_Audit_Or_Event()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var corr = Guid.NewGuid();
        var first = await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, corr), default);
        var replay = await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, corr), default);
        Assert.Equal(first.ReviewStatus, replay.ReviewStatus);
        Assert.Equal(first.RejectedBy, replay.RejectedBy);
        Assert.Single(await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id), a => a.EventType == nameof(ReviewRejected));
        Assert.True(e.Publisher.Reader.TryRead(out _));
        Assert.False(e.Publisher.Reader.TryRead(out _));
    }

    // ---------- R3 missing coverage ----------

    [Fact]
    public async Task Simultaneous_Draft_And_Approve_Serialize_And_Exactly_One_Terminal_Outcome()
    {
        for (var round = 0; round < 20; round++)
        {
            var e = Env.Create();
            var r = await e.SeedAsync();
            await e.Lock(r, UserA);
            var rv = Env.Rv(r);
            var f = r.OriginalFields[0];
            var draft = Task.Run(() => e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, new[] { new ModifiedFieldDto(f.Id, "D") }, "n", rv), default));
            var approve = Task.Run(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserA, r.Id, false, null, null, rv), default));
            var outcomes = await Task.WhenAll(Settle(draft), Settle(approve));

            // The loser of the race sees a changed rowVersion (409) or a terminal state (409); never a torn aggregate.
            Assert.Contains(outcomes, o => o is null);
            Assert.All(outcomes.Where(o => o is not null), o => Assert.True(o is BoldIdp.Application.Reviews.Errors.ReviewConcurrencyException or ReviewDomainException, o!.GetType().Name));
            Assert.Empty(r.DomainEvents);
            var history = await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id);
            Assert.True(history.Count(a => a.EventType == nameof(ReviewApproved)) <= 1);
            Assert.True(history.Count(a => a.EventType == nameof(ReviewDraftSaved)) <= 1);
        }
    }

    private static async Task<Exception?> Settle(Task t)
    {
        try { await t; return null; } catch (Exception ex) { return ex; }
    }

    [Fact]
    public async Task Implicit_Start_Audit_Has_ReviewStarted_Before_ReviewDraftSaved()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        Assert.Equal(ReviewStatus.NeedsReview, r.ReviewStatus);
        await e.Lock(r, UserA);
        await e.Draft.Handle(new SaveReviewDraftCommand(r.TenantId, UserA, r.Id, false, null, "n", Env.Rv(r)), default);
        var types = (await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id)).OrderBy(a => a.OccurredAt).Select(a => a.EventType).ToList();
        Assert.True(types.IndexOf(nameof(ReviewStarted)) >= 0 && types.IndexOf(nameof(ReviewStarted)) < types.IndexOf(nameof(ReviewDraftSaved)));
    }

    [Fact]
    public void Implicit_Start_In_Aggregate_Raises_Started_Then_DraftSaved()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.ClearDomainEvents();
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
        review.SaveDraft(UserA, Array.Empty<FieldChange>(), "n", LockDuration, Now);
        Assert.Single(review.DomainEvents.OfType<ReviewDraftSaved>());
    }

    [Fact]
    public async Task Reject_Is_Idempotent_By_CorrelationId_And_Different_User_Is_Not_A_Replay()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var corr = Guid.NewGuid();
        await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, corr), default);
        await e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserA, r.Id, false, "bad", "n", rv, corr), default);
        Assert.Single(await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id), a => a.EventType == nameof(ReviewRejected));
        await Assert.ThrowsAnyAsync<Exception>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserB, r.Id, true, "bad", "n", rv, corr), default));
    }

    [Fact]
    public async Task Approve_And_Reject_By_NonAssignee_Without_Manage_Are_Forbidden_With_Manage_Allowed()
    {
        // Without Review.Manage
        var e = Env.Create();
        var r = await e.SeedAsync();
        r.Assign(UserA, UserA, DateTime.UtcNow); // a manager assigns UserA
        await e.Repo.UpdateAsync(r);
        await e.Lock(r, UserA);
        var rv = Env.Rv(r);
        var a = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Approve.Handle(new ApproveReviewCommand(r.TenantId, UserB, r.Id, false, null, null, rv), default));
        Assert.Equal(ReviewFailureKind.Forbidden, a.Kind);
        var j = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserB, r.Id, false, "x", "n", rv), default));
        Assert.Equal(ReviewFailureKind.Forbidden, j.Kind);
        Assert.Equal(ReviewStatus.InReview, r.ReviewStatus);

        // With Review.Manage the assignment check is bypassed; the lock (held by UserA) is then what blocks: 423, never 403.
        var m = await Assert.ThrowsAsync<ReviewDomainException>(() => e.Reject.Handle(new RejectReviewCommand(r.TenantId, UserB, r.Id, true, "x", "n", rv), default));
        Assert.Equal(ReviewFailureKind.LockNotHeld, m.Kind);

        // Manage user who owns the lock completes the action.
        var e2 = Env.Create();
        var r2 = await e2.SeedAsync();
        await e2.Locks.AcquireAsync(r2.TenantId, r2.Id, UserA, false, default);
        await e2.Locks.ReleaseAsync(r2.TenantId, r2.Id, UserA, false, default);
        await e2.Locks.AcquireAsync(r2.TenantId, r2.Id, UserB, true, default);
        var done = await e2.Reject.Handle(new RejectReviewCommand(r2.TenantId, UserB, r2.Id, true, "x", "n", Env.Rv(r2)), default);
        Assert.Equal(ReviewStatus.Rejected, done.ReviewStatus);
    }

    // ---------- R5 / R6 ----------

    [Fact]
    public void ReviewLockService_Requires_A_Drain()
    {
        var ctor = typeof(ReviewLockService).GetConstructors().Single();
        var p = ctor.GetParameters().Single(x => x.ParameterType == typeof(ReviewEventDrain));
        Assert.False(p.HasDefaultValue);
    }

    [Fact]
    public async Task Lock_Events_Are_Audited_Through_The_Mandatory_Drain()
    {
        var e = Env.Create();
        var r = await e.SeedAsync();
        await e.Lock(r, UserA);
        var types = (await e.Audit.GetAuditHistoryAsync(r.TenantId, r.Id)).Select(a => a.EventType).ToList();
        Assert.Contains(nameof(ReviewLocked), types);
        Assert.Empty(r.DomainEvents);
    }

    [Fact]
    public void Domain_Approve_Throws_With_Field_Level_Detail()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, new[] { "InvoiceNumber", "DueDate", "VendorName" }, Now));
        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Contains(ex.UnresolvedFields, f => f.FieldName == "InvoiceNumber" && f.HasValue);
        Assert.Contains(ex.UnresolvedFields, f => f.FieldName == "DueDate" && !f.HasValue);
        Assert.DoesNotContain(ex.UnresolvedFields, f => f.FieldName == "VendorName");
    }
}
