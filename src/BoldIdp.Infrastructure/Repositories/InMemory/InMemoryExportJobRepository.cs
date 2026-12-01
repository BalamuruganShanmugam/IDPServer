using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

public sealed class InMemoryExportJobRepository : IExportJobRepository
{
    private readonly ConcurrentDictionary<Guid, ExportJob> _jobs = new();

    public Task SaveAsync(ExportJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task<ExportJob?> GetAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        _jobs.TryGetValue(exportJobId, out var job);
        return Task.FromResult(job);
    }

    public Task<IReadOnlyCollection<ExportJob>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<ExportJob>>(_jobs.Values.Where(j => j.DocumentId == documentId).OrderBy(j => j.CreatedOn).ToArray());

    public Task<IReadOnlyCollection<ExportJob>> GetByStatusAsync(ExportStatus status, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<ExportJob>>(_jobs.Values.Where(j => j.Status == status).OrderBy(j => j.CreatedOn).ToArray());

    public Task<IReadOnlyCollection<ExportJob>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<ExportJob>>(_jobs.Values.OrderBy(j => j.CreatedOn).ToArray());
}
