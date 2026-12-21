using BoldIdp.UnitTests.Reviews.Audit;
using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Drafts;

/// <summary>WP-S004R-08R2: publish failure handling (R1), retry (R3), dead letter (R4). D-S004R-08-04.</summary>
public sealed class ReviewWp08R2ReliabilityTests
{
    private sealed class FlakyPublisher : IReviewEventPublisher
    {
        public int FailuresLeft;
        public readonly List<ReviewDomainEvent> Published = new();

        public Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            if (FailuresLeft-- > 0) throw new InvalidOperationException("broker down");
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class ScriptedQueue : IBackgroundJobQueue
    {
        public int FailuresLeft;
        public Exception Failure = new InvalidOperationException("queue unavailable");
        public int Calls;
        public readonly List<Guid> Queued = new();

        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (FailuresLeft-- > 0) throw Failure;
            Queued.Add(jobId);
            return Task.CompletedTask;
        }

        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static Review ApprovedLikeRejected(out ReviewRejected evt)
    {
        var r = NewReview();
        evt = new ReviewRejected(r.Id, r.TenantId, UserA, "x", "n", Now);
        return r;
    }

    // ---------- R1 publisher failure ----------

    [Fact]
    public async Task PublishFailsAfterAuditWrite_Event_Is_Audited_And_Recorded_Not_Lost()
    {
        var audit = new InMemoryReviewAuditRepository();
        var failed = new InMemoryReviewFailedEventStore();
        var publisher = new FlakyPublisher { FailuresLeft = 1 };
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        var drain = new ReviewEventDrain(audit, publisher, TestIntegrity.Service, failed);

        await drain.DrainAsync(review, "corr-1");

        Assert.Contains(await audit.GetAuditHistoryAsync(review.TenantId, review.Id), a => a.EventType == nameof(ReviewRejected));
        Assert.Empty(review.DomainEvents);
        Assert.Empty(publisher.Published);
        var record = Assert.Single(await failed.GetFailedEventsAsync(review.TenantId));
        Assert.IsType<ReviewRejected>(record.Event);
    }

    [Fact]
    public async Task FailedEventRecorded_Carries_Failure_Evidence()
    {
        var failed = new InMemoryReviewFailedEventStore();
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        await new ReviewEventDrain(new InMemoryReviewAuditRepository(), new FlakyPublisher { FailuresLeft = 1 }, TestIntegrity.Service, failed).DrainAsync(review, "corr-7");

        var record = Assert.Single(await failed.GetFailedEventsAsync(review.TenantId));
        Assert.Equal("corr-7", record.CorrelationId);
        Assert.Equal("broker down", record.Error);
        Assert.Equal(nameof(InvalidOperationException), record.ErrorType);
        Assert.Equal(FailedEventState.PendingRetry, record.State);
        Assert.Equal(review.Id, record.Event.ReviewId);
        Assert.True(record.FailedAtUtc <= DateTime.UtcNow);
    }

    [Fact]
    public async Task PublishRetryEligibility_Republishes_Then_Is_No_Longer_Eligible()
    {
        var failed = new InMemoryReviewFailedEventStore();
        var publisher = new FlakyPublisher { FailuresLeft = 2 }; // initial publish + first retry fail
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        await new ReviewEventDrain(new InMemoryReviewAuditRepository(), publisher, TestIntegrity.Service, failed).DrainAsync(review, "c");
        var retrier = new ReviewFailedEventRetrier(failed, publisher, new InMemoryReviewDeadLetterStore(), new ReviewEventRetryOptions());

        Assert.Equal(0, await retrier.RetryAsync());
        Assert.Single(await failed.ListRetryableAsync());
        Assert.Equal(1, await retrier.RetryAsync());
        Assert.Empty(await failed.ListRetryableAsync());
        Assert.Single(publisher.Published);
        Assert.Equal(0, await retrier.RetryAsync()); // idempotent: nothing left to publish
        var record = Assert.Single(await failed.GetFailedEventsAsync(review.TenantId));
        Assert.Equal(FailedEventState.Republished, record.State);
        Assert.Equal(3, record.Attempts);
    }

    [Fact]
    public async Task Publish_Failure_Without_Store_Is_Not_Silent()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ReviewEventDrain(new InMemoryReviewAuditRepository(), new FlakyPublisher { FailuresLeft = 1 }, TestIntegrity.Service).DrainAsync(review, "c"));
    }

    // ---------- R3 retry / R4 dead letter ----------

    private static (ReviewEventConsumerHostedService Host, ScriptedQueue Queue, InMemoryReviewDeadLetterStore Dead, InMemoryReviewEventPublisher Publisher, InMemoryReviewRepository Repo) Build(int maxAttempts = 3)
    {
        var repo = new InMemoryReviewRepository();
        var queue = new ScriptedQueue();
        var dead = new InMemoryReviewDeadLetterStore();
        var publisher = new InMemoryReviewEventPublisher();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IReviewRepository>(repo);
        services.AddSingleton<IProcessingJobRepository>(new InMemoryProcessingJobRepository());
        services.AddSingleton<IBackgroundJobQueue>(queue);
        services.AddScoped<ReviewEventProcessor>();
        var sp = services.BuildServiceProvider();
        var host = new ReviewEventConsumerHostedService(publisher, sp.GetRequiredService<IServiceScopeFactory>(),
            new DefaultReviewEventRetryPolicy(TimeSpan.FromMilliseconds(1), maxAttempts), dead, NullLogger<ReviewEventConsumerHostedService>.Instance);
        return (host, queue, dead, publisher, repo);
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
    }

    [Fact]
    public async Task RetryExecuted_Transient_Failure_Is_Attempted_Again()
    {
        var (host, queue, dead, publisher, repo) = Build();
        var r = NewReview();
        await repo.SaveAsync(r);
        queue.FailuresLeft = 1;
        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await WaitAsync(() => queue.Calls >= 2);
        await host.StopAsync(default);
        Assert.True(queue.Calls >= 2);
        Assert.Empty(await dead.GetDeadLettersAsync(Tenant));
    }

    [Fact]
    public async Task RetryEventuallySucceeds_Queues_Job_Without_Dead_Letter()
    {
        var (host, queue, dead, publisher, repo) = Build();
        var r = NewReview();
        await repo.SaveAsync(r);
        queue.FailuresLeft = 2; // succeeds on attempt 3
        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await WaitAsync(() => queue.Queued.Count == 1);
        await host.StopAsync(default);
        Assert.Single(queue.Queued);
        Assert.Equal(3, queue.Calls);
        Assert.Empty(await dead.GetDeadLettersAsync(Tenant));
    }

    [Fact]
    public async Task RetryExhausted_And_RetryExhaustionMovesToDeadLetter()
    {
        var (host, queue, dead, publisher, repo) = Build();
        var r = NewReview();
        await repo.SaveAsync(r);
        queue.FailuresLeft = int.MaxValue;
        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await WaitAsync(() => dead.GetDeadLettersAsync(Tenant).Result.Count == 1);
        await host.StopAsync(default);

        Assert.Equal(3, queue.Calls);
        var item = Assert.Single(await dead.GetDeadLettersAsync(Tenant));
        Assert.Equal("RetriesExhausted", item.Reason);
        Assert.Equal(3, item.Attempts);
        Assert.Equal("queue unavailable", item.LastError);
        Assert.Equal(r.Id, item.Event.ReviewId);
    }

    [Fact]
    public async Task Permanent_Failure_Is_Dead_Lettered_Without_Retry()
    {
        var (host, queue, dead, publisher, repo) = Build();
        var r = NewReview();
        await repo.SaveAsync(r);
        queue.FailuresLeft = int.MaxValue;
        queue.Failure = new ArgumentException("bad job");
        await host.StartAsync(default);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await WaitAsync(() => dead.GetDeadLettersAsync(Tenant).Result.Count == 1);
        await host.StopAsync(default);
        Assert.Equal(1, queue.Calls);
        Assert.Equal("PermanentFailure", Assert.Single(await dead.GetDeadLettersAsync(Tenant)).Reason);
    }

    [Fact]
    public async Task DeadLetterQueryable_By_Review()
    {
        var dead = new InMemoryReviewDeadLetterStore();
        var a = new ReviewRejected(Guid.NewGuid(), Tenant, UserA, "x", null!, Now);
        var b = new ReviewRejected(Guid.NewGuid(), Tenant, UserA, "x", null!, Now);
        await dead.AddAsync(new ReviewDeadLetter { Event = a, Reason = "RetriesExhausted", ErrorType = "E", LastError = "e", Attempts = 3 });
        await dead.AddAsync(new ReviewDeadLetter { Event = b, Reason = "RetriesExhausted", ErrorType = "E", LastError = "e", Attempts = 3 });
        Assert.Equal(2, (await dead.GetDeadLettersAsync(Tenant)).Count);
        Assert.Equal(a.ReviewId, Assert.Single(await dead.GetDeadLettersAsync(Tenant, a.ReviewId)).Event.ReviewId);
    }

    [Fact]
    public void Retry_Policy_Schedule_Is_Exponential_And_Classifies_Errors()
    {
        var p = new DefaultReviewEventRetryPolicy();
        Assert.Equal(3, p.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), p.GetDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(2), p.GetDelay(2));
        Assert.True(p.IsTransient(new InvalidOperationException()));
        Assert.True(p.IsTransient(new TimeoutException()));
        Assert.False(p.IsTransient(new ArgumentException()));
    }
}
