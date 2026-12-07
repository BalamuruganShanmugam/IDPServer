using System.Threading.Channels;
using BoldIdp.Application.Processing;

namespace Bold.IDP.Infrastructure.Queues.InMemory;

/// <summary>Re-match jobs in memory, read by several workers at once.</summary>
public sealed class InMemoryRematchQueue : IRematchQueue
{
    private readonly Channel<Guid> _jobs = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });

    public async Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) => await _jobs.Writer.WriteAsync(jobId, cancellationToken);

    public async Task<Guid> DequeueAsync(CancellationToken cancellationToken) => await _jobs.Reader.ReadAsync(cancellationToken);
}
