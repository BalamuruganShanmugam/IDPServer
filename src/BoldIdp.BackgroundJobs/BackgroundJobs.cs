using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.BackgroundJobs;

public sealed record ProcessingQueueItem(Guid Id, string QueueName, string Payload, DateTimeOffset EnqueuedAtUtc);

public interface IProcessingQueue
{
    Task EnqueueAsync(string queueName, string payload, CancellationToken cancellationToken = default);
}

public interface IBackgroundJob
{
    Task ExecuteAsync(CancellationToken cancellationToken = default);
}

public sealed class NoOpProcessingQueue : IProcessingQueue
{
    public Task EnqueueAsync(string queueName, string payload, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public static class DependencyInjection
{
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddSingleton<IProcessingQueue, NoOpProcessingQueue>();
        return services;
    }
}