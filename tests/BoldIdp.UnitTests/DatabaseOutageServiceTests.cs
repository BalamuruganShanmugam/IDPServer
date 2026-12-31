using System.Runtime.CompilerServices;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>B1: an exception that leaves a background service stops the whole server, so a database outage must only make it wait and try again.</summary>
public sealed class DatabaseOutageServiceTests
{
    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) await Task.Delay(25);
    }

    [Fact]
    public async Task The_review_event_reader_reads_again_after_a_database_error()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var source = new FailingEventSource();
        using var host = new ReviewEventConsumerHostedService(source, services.GetRequiredService<IServiceScopeFactory>(),
            new DefaultReviewEventRetryPolicy(TimeSpan.FromMilliseconds(1), 1), new InMemoryReviewDeadLetterStore(), NullLogger<ReviewEventConsumerHostedService>.Instance);

        await host.StartAsync(default);
        await WaitForAsync(() => source.Reads >= 2);

        Assert.True(source.Reads >= 2);
        Assert.False(host.ExecuteTask!.IsCompleted);
        await host.StopAsync(default);
        Assert.True(host.ExecuteTask.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_email_import_waits_again_after_a_database_error(bool timeout)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        // A timeout of the database arrives as a cancellation, although nobody is stopping the server.
        var runs = new FailingRunStore(timeout ? new TaskCanceledException("timeout") : new InvalidOperationException("database unavailable"));
        using var host = new EmailIntakeHostedService(services.GetRequiredService<IServiceScopeFactory>(), runs, Options.Create(new EmailIntakeOptions()),
            TimeProvider.System, NullLogger<EmailIntakeHostedService>.Instance);

        await host.StartAsync(default);
        await WaitForAsync(() => runs.Waits >= 2);

        Assert.True(runs.Waits >= 2);
        Assert.False(host.ExecuteTask!.IsCompleted);
        await host.StopAsync(default);
        Assert.True(host.ExecuteTask.IsCompletedSuccessfully);
    }

    private sealed class FailingEventSource : IReviewEventSource
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);

        public async IAsyncEnumerable<ReviewDomainEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _reads) == 1) throw new InvalidOperationException("database unavailable");
            await Task.Delay(Timeout.Infinite, cancellationToken);
            yield break;
        }
    }

    private sealed class FailingRunStore(Exception first) : IEmailIntakeRunStore
    {
        private int _waits;
        public int Waits => Volatile.Read(ref _waits);

        public Task WaitForRequestAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _waits) == 1 ? Task.FromException(first) : Task.Delay(Timeout.Infinite, cancellationToken);

        public Task SaveRunAsync(IntegrationSyncJob run, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<IntegrationSyncJob>> GetRunsAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<IntegrationSyncJob>>([]);
        public Task<bool> IsHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task MarkHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryBeginRun(Guid sourceId) => true;
        public void EndRun(Guid sourceId) { }
        public void RequestRun(Guid sourceId) { }
        public IReadOnlyCollection<Guid> TakeRequestedRuns() => [];
    }
}
