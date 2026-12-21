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

/// <summary>WP-S004R-08R3: retry worker (R1), failure-recording strategy (R2), cancellation (R3), tenant scoping (R4). D-S004R-08-05.</summary>
public sealed class ReviewWp08R3ReliabilityCompletionTests
{
    private static readonly Guid OtherTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class FlakyPublisher : IReviewEventPublisher
    {
        public int FailuresLeft;
        public int Calls;
        public readonly List<ReviewDomainEvent> Published = new();

        public Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (FailuresLeft > 0) { FailuresLeft--; throw new InvalidOperationException("broker down"); }
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingFailedStore : IReviewFailedEventStore
    {
        public Task RecordAsync(FailedEventRecord record, CancellationToken cancellationToken = default) => throw new InvalidOperationException("store down");
        public Task UpdateAsync(FailedEventRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<FailedEventRecord>> ListRetryableAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FailedEventRecord>>(Array.Empty<FailedEventRecord>());
        public Task<IReadOnlyList<FailedEventRecord>> GetFailedEventsAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FailedEventRecord>>(Array.Empty<FailedEventRecord>());
    }

    private sealed class SpyLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public readonly List<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Entries = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class BlockingQueue : IBackgroundJobQueue
    {
        public int Calls;
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { Calls++; throw new InvalidOperationException("queue unavailable"); }
        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static ReviewRejected Rejected(Guid tenant) => new(Guid.NewGuid(), tenant, UserA, "x", "n", Now);

    private static FailedEventRecord Failed(ReviewDomainEvent e, bool transient = true) =>
        new() { Event = e, CorrelationId = "c", Error = "broker down", ErrorType = nameof(InvalidOperationException), Transient = transient };

    private static (ReviewFailedEventRetryHostedService Host, InMemoryReviewFailedEventStore Failed, InMemoryReviewDeadLetterStore Dead, FlakyPublisher Publisher) BuildRetryHost(ReviewEventRetryOptions options)
    {
        var failed = new InMemoryReviewFailedEventStore();
        var dead = new InMemoryReviewDeadLetterStore();
        var publisher = new FlakyPublisher();
        var services = new ServiceCollection();
        services.AddSingleton<IReviewFailedEventStore>(failed);
        services.AddSingleton<IReviewDeadLetterStore>(dead);
        services.AddSingleton<IReviewEventPublisher>(publisher);
        services.AddSingleton(options);
        services.AddScoped<ReviewFailedEventRetrier>();
        var sp = services.BuildServiceProvider();
        return (new ReviewFailedEventRetryHostedService(sp.GetRequiredService<IServiceScopeFactory>(), options, NullLogger<ReviewFailedEventRetryHostedService>.Instance), failed, dead, publisher);
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "condition not reached in time");
    }

    // ---------- R1 hosted retry worker ----------

    [Fact]
    public async Task HostedServiceRetriesFailedEvent()
    {
        var (host, failed, _, publisher) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 0.01 });
        publisher.FailuresLeft = 1; // first sweep fails, second succeeds
        await failed.RecordAsync(Failed(Rejected(Tenant)));
        await host.StartAsync(default);
        await WaitAsync(() => publisher.Published.Count == 1);
        await host.StopAsync(default);

        var record = Assert.Single(await failed.GetFailedEventsAsync(Tenant));
        Assert.Equal(FailedEventState.Republished, record.State);
        Assert.Equal(3, record.Attempts); // initial failed publish + failed retry + successful retry
    }

    [Fact]
    public async Task HostedServiceMovesToDeadLetter()
    {
        var (host, failed, dead, publisher) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 0.01, MaxRetryCount = 3 });
        publisher.FailuresLeft = int.MaxValue;
        await failed.RecordAsync(Failed(Rejected(Tenant)));
        await host.StartAsync(default);
        await WaitAsync(() => dead.GetDeadLettersAsync(Tenant).Result.Count == 1);
        await host.StopAsync(default);

        var letter = Assert.Single(await dead.GetDeadLettersAsync(Tenant));
        Assert.Equal(ReviewFailedEventRetrier.RetriesExhaustedReason, letter.Reason);
        Assert.Equal(3, letter.Attempts);
        Assert.Equal(FailedEventState.DeadLettered, Assert.Single(await failed.GetFailedEventsAsync(Tenant)).State);
        Assert.Empty(await failed.ListRetryableAsync()); // not retried again
        var calls = publisher.Calls;
        await Task.Delay(60);
        Assert.Equal(calls, publisher.Calls);
    }

    [Fact]
    public async Task HostedServiceMovesPermanentFailureToDeadLetterWithoutRetry()
    {
        var (host, failed, dead, publisher) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 0.01 });
        await failed.RecordAsync(Failed(Rejected(Tenant), transient: false));
        await host.StartAsync(default);
        await WaitAsync(() => dead.GetDeadLettersAsync(Tenant).Result.Count == 1);
        await host.StopAsync(default);

        Assert.Equal(0, publisher.Calls);
        Assert.Equal(ReviewFailedEventRetrier.PermanentFailureReason, Assert.Single(await dead.GetDeadLettersAsync(Tenant)).Reason);
    }

    [Fact]
    public async Task HostedServiceRespectsRetryInterval()
    {
        var (host, failed, _, publisher) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 3600 });
        publisher.FailuresLeft = int.MaxValue;
        await failed.RecordAsync(Failed(Rejected(Tenant)));
        await host.StartAsync(default);
        await WaitAsync(() => publisher.Calls == 1); // immediate first sweep
        await Task.Delay(150);
        Assert.Equal(1, publisher.Calls); // next sweep is an hour away
        await host.StopAsync(default);
    }

    [Fact]
    public async Task HostedServiceDisabled_DoesNotRetry()
    {
        var (host, failed, _, publisher) = BuildRetryHost(new ReviewEventRetryOptions { Enabled = false, RetrySweepIntervalSeconds = 0.01 });
        await failed.RecordAsync(Failed(Rejected(Tenant)));
        await host.StartAsync(default);
        await Task.Delay(100);
        await host.StopAsync(default);
        Assert.Equal(0, publisher.Calls);
    }

    [Fact]
    public async Task HostedServiceStopsCleanly()
    {
        var (host, _, _, _) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 3600 });
        await host.StartAsync(default);
        await Task.Delay(30);
        await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(host.ExecuteTask is null or { IsCompleted: true });
    }

    // ---------- R2 failure recording strategy ----------

    [Fact]
    public async Task RecordAsyncFailureFailsRequest()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        var audit = new InMemoryReviewAuditRepository();
        var drain = new ReviewEventDrain(audit, new FlakyPublisher { FailuresLeft = 1 }, TestIntegrity.Service, new ThrowingFailedStore());

        var ex = await Assert.ThrowsAsync<ReviewEventRecordingException>(() => drain.DrainAsync(review, "corr-9"));
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        // the audit trail still holds the event, so it can be reconciled
        Assert.Contains(await audit.GetAuditHistoryAsync(review.TenantId, review.Id), a => a.EventType == nameof(ReviewRejected));
    }

    [Fact]
    public async Task RecordAsyncFailureProducesEvidence()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        var log = new SpyLogger<ReviewEventDrain>();
        var drain = new ReviewEventDrain(new InMemoryReviewAuditRepository(), new FlakyPublisher { FailuresLeft = 1 }, TestIntegrity.Service, new ThrowingFailedStore(), null, log);

        var ex = await Assert.ThrowsAsync<ReviewEventRecordingException>(() => drain.DrainAsync(review, "corr-9"));
        var critical = Assert.Single(log.Entries, l => l.Level == Microsoft.Extensions.Logging.LogLevel.Critical);
        foreach (var needle in new[] { review.Id.ToString(), review.TenantId.ToString(), "corr-9", "broker down", "store down", nameof(ReviewRejected) })
        {
            Assert.Contains(needle, critical.Text);
            Assert.Contains(needle, ex.Message);
        }
    }

    [Fact]
    public async Task PermanentPublishFailure_Is_Recorded_As_NonTransient()
    {
        var review = NewReview();
        review.AcquireLock(UserA, LockDuration, Now);
        review.Reject(UserA, "bad", "n", Now);
        var failed = new InMemoryReviewFailedEventStore();
        var publisher = new PermanentPublisher();
        await new ReviewEventDrain(new InMemoryReviewAuditRepository(), publisher, TestIntegrity.Service, failed, new DefaultReviewEventRetryPolicy()).DrainAsync(review, "c");
        Assert.False(Assert.Single(await failed.GetFailedEventsAsync(review.TenantId)).Transient);
    }

    private sealed class PermanentPublisher : IReviewEventPublisher
    {
        public Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default) => throw new ArgumentException("bad payload");
    }

    // ---------- R3 cancellation ----------

    private static (ReviewEventConsumerHostedService Host, BlockingQueue Queue, InMemoryReviewDeadLetterStore Dead, InMemoryReviewEventPublisher Publisher, InMemoryReviewRepository Repo) BuildConsumer(TimeSpan delay)
    {
        var repo = new InMemoryReviewRepository();
        var queue = new BlockingQueue();
        var dead = new InMemoryReviewDeadLetterStore();
        var publisher = new InMemoryReviewEventPublisher();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IReviewRepository>(repo);
        services.AddSingleton<IProcessingJobRepository>(new InMemoryProcessingJobRepository());
        services.AddSingleton<IBackgroundJobQueue>(queue);
        services.AddScoped<ReviewEventProcessor>();
        var sp = services.BuildServiceProvider();
        var host = new ReviewEventConsumerHostedService(publisher, sp.GetRequiredService<IServiceScopeFactory>(), new DefaultReviewEventRetryPolicy(delay, 3), dead, NullLogger<ReviewEventConsumerHostedService>.Instance);
        return (host, queue, dead, publisher, repo);
    }

    [Fact]
    public async Task CancellationDuringRetryDelay_Interrupts_Backoff_And_Keeps_The_Event_Traceable()
    {
        var (host, queue, dead, publisher, repo) = BuildConsumer(TimeSpan.FromMinutes(10));
        var r = NewReview();
        await repo.SaveAsync(r);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await host.StartAsync(default);
        await WaitAsync(() => queue.Calls == 1); // first attempt failed, now in a 10 minute backoff

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(1, queue.Calls); // no further attempt after the stop
        var letter = Assert.Single(await dead.GetDeadLettersAsync(r.TenantId));
        Assert.Equal("ShutdownInterrupted", letter.Reason);
    }

    [Fact]
    public async Task HostedServiceStopsDuringBackoff_And_NoLeakedTasks()
    {
        var (host, queue, _, publisher, repo) = BuildConsumer(TimeSpan.FromMinutes(10));
        var r = NewReview();
        await repo.SaveAsync(r);
        await publisher.PublishAsync(new ReviewSuperseded(r.Id, r.TenantId, ReviewStatus.NeedsReview, Review.SchemaChangedReason, "n", Now));
        await host.StartAsync(default);
        await WaitAsync(() => queue.Calls == 1);
        await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(host.ExecuteTask!.IsCompleted); // NoLeakedTasks: the background loop has finished
        Assert.False(host.ExecuteTask.IsFaulted);
    }

    [Fact]
    public async Task RetryWorker_Cancelled_While_Waiting_Completes_Without_Leaking()
    {
        var (host, _, _, _) = BuildRetryHost(new ReviewEventRetryOptions { RetrySweepIntervalSeconds = 3600 });
        await host.StartAsync(default);
        await Task.Delay(30);
        await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(host.ExecuteTask!.IsCompleted);
        Assert.False(host.ExecuteTask.IsFaulted);
    }

    // ---------- R4 tenant scoping ----------

    [Fact]
    public async Task TenantIsolationFailedEvents()
    {
        var store = new InMemoryReviewFailedEventStore();
        var mine = Rejected(Tenant);
        var theirs = Rejected(OtherTenant);
        await store.RecordAsync(Failed(mine));
        await store.RecordAsync(Failed(theirs));

        Assert.Equal(mine.ReviewId, Assert.Single(await store.GetFailedEventsAsync(Tenant)).Event.ReviewId);
        Assert.Equal(theirs.ReviewId, Assert.Single(await store.GetFailedEventsAsync(OtherTenant)).Event.ReviewId);
        Assert.Empty(await store.GetFailedEventsAsync(Tenant, theirs.ReviewId)); // review id of another tenant yields nothing
    }

    [Fact]
    public async Task TenantIsolationDeadLetters()
    {
        var store = new InMemoryReviewDeadLetterStore();
        var mine = Rejected(Tenant);
        var theirs = Rejected(OtherTenant);
        await store.AddAsync(new ReviewDeadLetter { Event = mine, Reason = "r", ErrorType = "E", LastError = "e", Attempts = 1 });
        await store.AddAsync(new ReviewDeadLetter { Event = theirs, Reason = "r", ErrorType = "E", LastError = "e", Attempts = 1 });

        Assert.Equal(mine.ReviewId, Assert.Single(await store.GetDeadLettersAsync(Tenant)).Event.ReviewId);
        Assert.Empty(await store.GetDeadLettersAsync(Tenant, theirs.ReviewId));
    }

    [Fact]
    public async Task CrossTenantQueryDenied()
    {
        var failed = new InMemoryReviewFailedEventStore();
        var dead = new InMemoryReviewDeadLetterStore();
        await failed.RecordAsync(Failed(Rejected(Tenant)));
        await dead.AddAsync(new ReviewDeadLetter { Event = Rejected(Tenant), Reason = "r", ErrorType = "E", LastError = "e", Attempts = 1 });

        // no tenant means no query: there is no "all tenants" overload for support tooling
        await Assert.ThrowsAsync<ArgumentException>(() => failed.GetFailedEventsAsync(Guid.Empty));
        await Assert.ThrowsAsync<ArgumentException>(() => dead.GetDeadLettersAsync(Guid.Empty));
        Assert.Empty(await failed.GetFailedEventsAsync(OtherTenant));
        Assert.Empty(await dead.GetDeadLettersAsync(OtherTenant));
    }
}
