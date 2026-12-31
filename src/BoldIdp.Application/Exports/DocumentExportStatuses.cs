using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.Exports;

/// <summary>
/// The export status of whole documents, sent with the document list and the document page. Everyone who may see the document may see
/// it; the exports themselves still need Review.Read.
/// </summary>
public sealed class DocumentExportStatuses
{
    public const string Exporting = "Exporting";
    public const string PartlyExported = "PartlyExported";
    public const string Waiting = "Waiting";
    public const string Exported = "Exported";
    public const string ExportFailed = "ExportFailed";

    private readonly IExportJobRepository _jobs;
    private readonly IIntegrationDestinationRepository _destinations;

    public DocumentExportStatuses(IExportJobRepository jobs, IIntegrationDestinationRepository destinations)
    {
        _jobs = jobs;
        _destinations = destinations;
    }

    public async Task<DocumentExportDto> ForAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Combine(await _jobs.StatesAsync(documentId, cancellationToken), await PausedAsync(cancellationToken));

    /// <summary>Every document that has an export; the others are not exported.</summary>
    public async Task<IReadOnlyDictionary<Guid, DocumentExportDto>> AllAsync(CancellationToken cancellationToken = default)
    {
        var paused = await PausedAsync(cancellationToken);
        return (await _jobs.StatesAsync(null, cancellationToken)).GroupBy(state => state.DocumentId).ToDictionary(group => group.Key, group => Combine(group, paused));
    }

    /// <summary>The documents of one page; those without an export are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, DocumentExportDto>> ForManyAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken = default)
    {
        var paused = await PausedAsync(cancellationToken);
        var result = new Dictionary<Guid, DocumentExportDto>();
        foreach (var id in documentIds.Distinct())
        {
            if (await _jobs.StatesAsync(id, cancellationToken) is { Count: > 0 } states) result[id] = Combine(states, paused);
        }

        return result;
    }

    public static readonly DocumentExportDto None = new() { Status = ExportQueryService.NotExported };

    private async Task<IReadOnlyDictionary<string, bool>> PausedAsync(CancellationToken cancellationToken) =>
        (await _destinations.GetAllByTenantAsync(ExportExecutor.DefaultTenantId, cancellationToken)).ToDictionary(d => d.Id.ToString(), d => !d.IsEnabled, StringComparer.OrdinalIgnoreCase);

    /// <param name="paused">The saved destinations and whether each is paused.</param>
    private static DocumentExportDto Combine(IEnumerable<ExportState> states, IReadOnlyDictionary<string, bool> paused)
    {
        // The latest export of each destination counts. An error that belongs to no destination counts until a later export replaces it.
        var newest = states.OrderByDescending(s => s.CreatedOn).ToList();
        var current = newest.DistinctBy(s => s.DestinationId).Where(s => s.DestinationId.Length > 0 || s == newest[0]).ToList();

        // A deleted destination does not count, unless the document has no other.
        bool Deleted(ExportState s) => Guid.TryParse(s.DestinationId, out _) && !paused.ContainsKey(s.DestinationId);
        if (current.Any(s => !Deleted(s))) current.RemoveAll(Deleted);
        if (current.Count == 0) return None;

        var delivered = current.Where(s => s.Status == ExportStatus.Exported).ToList();
        var failed = current.Where(s => s.Status == ExportStatus.FailedPermanent).ToList();
        var held = current.Where(s => s.Status is ExportStatus.Pending or ExportStatus.Queued or ExportStatus.Failed && paused.GetValueOrDefault(s.DestinationId)).ToList();
        var sending = current.Except(delivered).Except(failed).Except(held).ToList();
        return new DocumentExportDto
        {
            Status = sending.Count > 0 ? Exporting
                : delivered.Count == current.Count ? Exported
                : delivered.Count > 0 ? PartlyExported
                : held.Count > 0 ? Waiting
                : ExportFailed,
            Delivered = delivered.Count,
            Failed = failed.Count,
            Paused = held.Count,
            Sending = sending.Count,
            Total = current.Count,
            ExportId = failed.Concat(sending).Concat(held).Concat(delivered).First().Id,
            CanRetry = failed.Any(s => !Deleted(s)),
        };
    }
}
