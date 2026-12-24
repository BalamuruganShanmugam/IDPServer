using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Abstractions.Repositories;

public interface IExportJobRepository
{
    Task SaveAsync(ExportJob job, CancellationToken cancellationToken = default);

    Task<ExportJob?> GetAsync(Guid exportJobId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetByStatusAsync(ExportStatus status, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExportJob>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>The exports of one destination that are not delivered: waiting, running or failed.</summary>
    async Task<IReadOnlyCollection<ExportJob>> UnfinishedAsync(string destinationId, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(cancellationToken)).Where(j => j.DestinationId == destinationId && j.Status != ExportStatus.Exported).ToArray();

    /// <summary>
    /// Saves the mapping of the destination's unfinished exports of one schema that have none (created before 0001). Writes only the
    /// mapping, so an export that is running is not disturbed.
    /// </summary>
    async Task SaveMissingMappingAsync(string destinationId, string schemaId, string mapping, CancellationToken cancellationToken = default)
    {
        foreach (var job in (await UnfinishedAsync(destinationId, cancellationToken)).Where(j => j.MappingSnapshot is null && string.Equals(j.SchemaId, schemaId, StringComparison.OrdinalIgnoreCase)))
            await ReplaceMappingAsync(job.Id, mapping, cancellationToken);
    }

    /// <summary>Replaces the saved mapping of an export that is not delivered. Writes only the mapping.</summary>
    async Task ReplaceMappingAsync(Guid exportJobId, string mapping, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(exportJobId, cancellationToken) is not { } job || job.Status == ExportStatus.Exported) return;
        job.SetMapping(mapping);
        await SaveAsync(job, cancellationToken);
    }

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

    /// <summary>The state of every export, or of one document's, without its payload.</summary>
    async Task<IReadOnlyCollection<ExportState>> StatesAsync(Guid? documentId, CancellationToken cancellationToken = default) =>
        (documentId is { } id ? await GetByDocumentAsync(id, cancellationToken) : await GetAllAsync(cancellationToken))
            .Select(job => new ExportState(job.Id, job.DocumentId, job.DestinationId, job.Status, job.CreatedOn)).ToArray();

    /// <summary>How many export jobs are in each status.</summary>
    async Task<IReadOnlyDictionary<ExportStatus, int>> CountByStatusAsync(CancellationToken cancellationToken = default) =>
        (await GetAllAsync(cancellationToken)).GroupBy(job => job.Status).ToDictionary(group => group.Key, group => group.Count());
}

/// <summary>What is needed to tell a document's export status.</summary>
public sealed record ExportState(Guid Id, Guid DocumentId, string DestinationId, ExportStatus Status, DateTimeOffset CreatedOn);

/// <summary>One page of export jobs and how many jobs matched in total.</summary>
public sealed record ExportJobPage(IReadOnlyCollection<ExportJob> Items, int Total);

