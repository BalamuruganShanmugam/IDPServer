using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Exports;

/// <summary>
/// Export history and audit integration (S-009A §10). Every export lifecycle event is kept in the append-only export event store
/// (Export History) and also written to the document's audit trail, which feeds Document History and Audit History. The document's
/// status is never changed (§22); a failure to write the document trail never fails the export itself.
/// </summary>
public sealed class AuditingExportEventRepository : IExportEventRepository
{
    private readonly IExportEventRepository _inner;
    private readonly IExportJobRepository _jobs;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly ILogger<AuditingExportEventRepository> _logger;

    public AuditingExportEventRepository(IExportEventRepository inner, IExportJobRepository jobs, BoldIdp.Domain.IDocumentRepository documents, ILogger<AuditingExportEventRepository> logger)
    {
        _inner = inner;
        _jobs = jobs;
        _documents = documents;
        _logger = logger;
    }

    public async Task AddAsync(ExportEvent exportEvent, CancellationToken cancellationToken = default)
    {
        await _inner.AddAsync(exportEvent, cancellationToken);
        try
        {
            var job = await _jobs.GetAsync(exportEvent.ExportJobId, cancellationToken);
            var document = job is null ? null : await _documents.GetByIdAsync(job.DocumentId, cancellationToken);
            if (document is null)
            {
                return;
            }

            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["exportJobId"] = exportEvent.ExportJobId.ToString(),
                ["correlationId"] = exportEvent.CorrelationId
            };
            if (!string.IsNullOrWhiteSpace(exportEvent.Detail)) metadata["detail"] = exportEvent.Detail;
            document.AddAudit(exportEvent.EventType, null, exportEvent.CorrelationId, metadata, exportEvent.OccurredAt);
            await _documents.UpsertAsync(document, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Export event {EventType} for ExportJob {JobId} was stored but not added to the document audit trail.", exportEvent.EventType, exportEvent.ExportJobId);
        }
    }

    public Task<IReadOnlyCollection<ExportEvent>> GetByExportJobAsync(Guid exportJobId, CancellationToken cancellationToken = default) =>
        _inner.GetByExportJobAsync(exportJobId, cancellationToken);
}
