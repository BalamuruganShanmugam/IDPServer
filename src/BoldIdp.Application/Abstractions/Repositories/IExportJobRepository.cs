using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Abstractions.Repositories;

public interface IExportJobRepository
{
    Task SaveAsync(ExportJob job, CancellationToken cancellationToken = default);

    Task<ExportJob?> GetAsync(Guid exportJobId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetByStatusAsync(ExportStatus status, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of export jobs, newest first, optionally for one status and/or one document, and the number that match. The database
    /// does the filtering, sorting and paging; the default does it in memory.
    /// </summary>
    Task<ExportJobPage> QueryAsync(ExportStatus? status, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        QueryAsync(status, documentId, null, page, pageSize, cancellationToken);

    /// <summary>As above, limited to <paramref name="documentIds"/> when it is not null (the caller's schema scope, FR-011).</summary>
    async Task<ExportJobPage> QueryAsync(ExportStatus? status, Guid? documentId, IReadOnlyCollection<Guid>? documentIds, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var all = (await GetAllAsync(cancellationToken))
            .Where(job => (status is null || job.Status == status) && (documentId is null || job.DocumentId == documentId))
            .Where(job => documentIds is null || documentIds.Contains(job.DocumentId))
            .OrderByDescending(job => job.CreatedOn)
            .ToList();
        return new ExportJobPage(all.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), all.Count);
    }

    /// <summary>How many export jobs are in each status.</summary>
    async Task<IReadOnlyDictionary<ExportStatus, int>> CountByStatusAsync(CancellationToken cancellationToken = default) =>
        (await GetAllAsync(cancellationToken)).GroupBy(job => job.Status).ToDictionary(group => group.Key, group => group.Count());
}

/// <summary>One page of export jobs and how many jobs matched in total.</summary>
public sealed record ExportJobPage(IReadOnlyCollection<ExportJob> Items, int Total);

