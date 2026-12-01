using BoldIdp.Domain.Processing;

namespace BoldIdp.Application.Abstractions.Repositories;

public interface IProcessingJobRepository
{
    Task SaveAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default);

    Task<DocumentProcessingJob?> GetAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task UpdateAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<DocumentProcessingJob>>
        GetQueuedJobsAsync(
            CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<DocumentProcessingJob>>
        GetAllAsync(
            CancellationToken cancellationToken = default);
}
