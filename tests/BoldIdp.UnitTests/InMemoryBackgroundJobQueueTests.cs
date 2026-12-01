using Bold.IDP.Infrastructure.Queues.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class InMemoryBackgroundJobQueueTests
{
    [Fact]
    public async Task QueueAsync_And_DequeueAsync_Should_Return_Queued_JobId()
    {
        var queue = new InMemoryBackgroundJobQueue();
        var jobId = Guid.NewGuid();

        await queue.QueueAsync(jobId);

        var dequeued = await queue.DequeueAsync(CancellationToken.None);

        Assert.Equal(jobId, dequeued);
    }

    [Fact]
    public async Task DequeueAsync_Should_Preserve_FIFO_Order()
    {
        var queue = new InMemoryBackgroundJobQueue();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();

        await queue.QueueAsync(first);
        await queue.QueueAsync(second);
        await queue.QueueAsync(third);

        var results = new[]
        {
            await queue.DequeueAsync(CancellationToken.None),
            await queue.DequeueAsync(CancellationToken.None),
            await queue.DequeueAsync(CancellationToken.None)
        };

        Assert.Equal(new[] { first, second, third }, results);
    }

    [Fact]
    public async Task QueueAsync_Should_Support_Multiple_Producers()
    {
        var queue = new InMemoryBackgroundJobQueue();
        var jobIds = Enumerable.Range(0, 64).Select(_ => Guid.NewGuid()).ToArray();

        await Task.WhenAll(jobIds.Select(jobId => queue.QueueAsync(jobId)));

        var dequeued = new List<Guid>();
        for (var index = 0; index < jobIds.Length; index++)
        {
            dequeued.Add(await queue.DequeueAsync(CancellationToken.None));
        }

        Assert.Equal(jobIds, dequeued);
    }

    [Fact]
    public async Task DequeueAsync_Should_Support_Multiple_Consumers()
    {
        var queue = new InMemoryBackgroundJobQueue();
        var jobIds = Enumerable.Range(0, 32).Select(_ => Guid.NewGuid()).ToArray();

        var consumers = Enumerable.Range(0, jobIds.Length)
            .Select(_ => queue.DequeueAsync(CancellationToken.None))
            .ToArray();

        await Task.WhenAll(jobIds.Select(jobId => queue.QueueAsync(jobId)));

        var dequeued = await Task.WhenAll(consumers);

        Assert.Equal(jobIds.Length, dequeued.Length);
        Assert.Equal(jobIds.Length, dequeued.Distinct().Count());
        Assert.All(jobIds, jobId => Assert.Contains(jobId, dequeued));
    }

    [Fact]
    public async Task QueueAsync_Should_Respect_Cancellation()
    {
        var queue = new InMemoryBackgroundJobQueue();
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        var exception = await Record.ExceptionAsync(async () =>
        {
            await queue.QueueAsync(Guid.NewGuid(), cancellationTokenSource.Token);
        });

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
    }

    [Fact]
    public async Task DequeueAsync_Should_Respect_Cancellation()
    {
        var queue = new InMemoryBackgroundJobQueue();
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        var exception = await Record.ExceptionAsync(async () =>
        {
            await queue.DequeueAsync(cancellationTokenSource.Token);
        });

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
    }
}
