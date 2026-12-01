using System.Threading.Channels;
using Bold.IDP.Application.Abstractions.Queue;

namespace Bold.IDP.Infrastructure.Queues.InMemory;

public sealed class InMemoryBackgroundJobQueue : IBackgroundJobQueue
{
    private readonly Channel<Guid> _jobs;

    public InMemoryBackgroundJobQueue()
    {
        _jobs = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    public async Task QueueAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await _jobs.Writer.WriteAsync(jobId, cancellationToken);
    }

    public async Task<Guid> DequeueAsync(
        CancellationToken cancellationToken)
    {
        return await _jobs.Reader.ReadAsync(cancellationToken);
    }
}
