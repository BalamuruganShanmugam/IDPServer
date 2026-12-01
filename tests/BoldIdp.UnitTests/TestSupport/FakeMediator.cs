using MediatR;

namespace BoldIdp.UnitTests.TestSupport;

internal sealed class FakeMediator : IMediator
{
    private readonly Func<object, object?> _handler;

    public FakeMediator(Func<object, object?> handler)
    {
        _handler = handler;
    }

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult((TResponse)_handler(request)!);
    }

    public Task<object?> Send(object request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_handler(request));
    }

    public Task Publish(object notification, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
        => Task.CompletedTask;

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        return Empty<TResponse>();
    }

    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
    {
        return Empty<object?>();
    }

    private static async IAsyncEnumerable<T> Empty<T>()
    {
        yield break;
    }
}
