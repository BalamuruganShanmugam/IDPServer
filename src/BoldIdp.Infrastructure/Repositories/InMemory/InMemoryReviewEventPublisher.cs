using System.Threading.Channels;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>
/// Phase 1 in-process queue of ReviewApproved / ReviewRejected outcomes (S-004R §9.2).
/// Capacity <see cref="DefaultCapacity"/> events; when full, <see cref="PublishAsync"/> waits for the consumer (back-pressure,
/// no event is dropped) and honours the caller's cancellation token. Replaced by the transactional outbox in Phase 2
/// (D-S004R-07-02, D-S004R-08-03).
/// </summary>
public sealed class InMemoryReviewEventPublisher : IReviewEventPublisher, IReviewEventSource
{
    public const int DefaultCapacity = 1024;

    private readonly Channel<ReviewDomainEvent> _channel;

    public InMemoryReviewEventPublisher() : this(DefaultCapacity)
    {
    }

    public InMemoryReviewEventPublisher(int capacity) =>
        _channel = Channel.CreateBounded<ReviewDomainEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });

    public ChannelReader<ReviewDomainEvent> Reader => _channel.Reader;

    public IAsyncEnumerable<ReviewDomainEvent> ReadAllAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAllAsync(cancellationToken);

    public async Task PublishAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken = default) =>
        await _channel.Writer.WriteAsync(domainEvent, cancellationToken);
}
