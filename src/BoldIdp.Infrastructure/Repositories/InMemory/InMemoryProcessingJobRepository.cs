using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Processing;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

public sealed class InMemoryProcessingJobRepository : IProcessingJobRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, DocumentProcessingJob> _jobs = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "processing-job";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(DocumentProcessingJob);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _jobs.Values.Select(job => new BoldIdp.Infrastructure.Persistence.PersistentItem(job.JobId.ToString("D"), null, job)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var job in items.Select(item => item.Entity).OfType<DocumentProcessingJob>())
        {
            _jobs[job.JobId] = job;
        }
    }

    public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.JobId] = job;
        return Task.CompletedTask;
    }

    public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        _jobs.TryGetValue(jobId, out var job);
        return Task.FromResult(job);
    }

    public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.JobId] = job;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<DocumentProcessingJob> jobs = _jobs.Values
            .Where(job => string.Equals(job.Status, "Queued", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return Task.FromResult(jobs);
    }

    public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<DocumentProcessingJob> jobs = _jobs.Values.ToArray();
        return Task.FromResult(jobs);
    }
}
