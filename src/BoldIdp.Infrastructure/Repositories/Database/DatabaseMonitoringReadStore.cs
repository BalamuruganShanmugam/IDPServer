using BoldIdp.Application.Monitoring;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Home, Monitor and Analytics facts in SQL (ST-011): grouped counts and narrow, period-bounded projections, never change-tracked
/// and never the whole table. Same rules as <see cref="RepositoryMonitoringReadStore"/> (see <see cref="MonitoringFacts"/>).
/// </summary>
public sealed class DatabaseMonitoringReadStore : IMonitoringReadStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseMonitoringReadStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<IReadOnlyList<LiveDocumentCount>> CountLiveDocumentsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var live = MonitoringFacts.LiveStatuses;
        var rows = await db.Documents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && live.Contains(x.Status))
            .GroupBy(x => new { x.Status, x.CurrentStage, x.SchemaName })
            .Select(g => new { g.Key.Status, g.Key.CurrentStage, g.Key.SchemaName, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.Select(x => new LiveDocumentCount(x.Status, x.CurrentStage, x.SchemaName, x.Count)).ToArray();
    }

    public async Task<IReadOnlyDictionary<DateTimeOffset, int>> CountReceivedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, TimeInterval interval, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var (start, end) = (from.UtcDateTime, to.UtcDateTime);
        var hourly = interval == TimeInterval.Hour;
        var rows = await InSchemas(db.Documents.AsNoTracking(), schemaNames)
            .Where(x => x.TenantId == tenantId && x.CreatedAt >= start && x.CreatedAt < end)
            .GroupBy(x => new { x.CreatedAt.Year, x.CreatedAt.Month, x.CreatedAt.Day, Hour = hourly ? x.CreatedAt.Hour : 0 })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Hour, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(x => new DateTimeOffset(x.Year, x.Month, x.Day, x.Hour, 0, 0, TimeSpan.Zero), x => x.Count);
    }

    public async Task<IReadOnlyDictionary<string, int>> CountSourcesAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var (start, end) = (from.UtcDateTime, to.UtcDateTime);
        var rows = await InSchemas(db.Documents.AsNoTracking(), schemaNames)
            .Where(x => x.TenantId == tenantId && x.CreatedAt >= start && x.CreatedAt < end)
            .GroupBy(x => x.SourceSystem)
            .Select(g => new { Source = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(x => x.Source ?? string.Empty).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
    }

    public async Task<IReadOnlyList<FinishedDocumentRow>> GetFinishedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var finished = MonitoringFacts.FinishedStatuses;
        var rows = await db.Documents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && finished.Contains(x.Status))
            .Where(x => (x.ReviewCompletedAtUtc ?? x.UpdatedAtUtc) >= from && (x.ReviewCompletedAtUtc ?? x.UpdatedAtUtc) < to)
            .Select(x => new { x.Id, x.Status, x.SchemaName, x.CreatedAt, x.ReviewCompletedAtUtc, x.UpdatedAtUtc })
            .ToListAsync(cancellationToken);
        return rows.Select(x => new FinishedDocumentRow(x.Id, x.Status, x.SchemaName, MonitoringFacts.Utc(x.CreatedAt), x.ReviewCompletedAtUtc ?? x.UpdatedAtUtc)).ToArray();
    }

    public async Task<IReadOnlyList<DecidedReviewRow>> GetDecidedReviewsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var start = from.UtcDateTime;
        // A decision also sets UpdatedAt, and a decided review never changes again, so UpdatedAt >= from keeps every review decided in the period.
        var reviews = await db.Reviews.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (x.ReviewStatus == ReviewStatus.Approved || x.ReviewStatus == ReviewStatus.Rejected) && x.UpdatedAt >= start)
            .ToListAsync(cancellationToken);
        var ids = reviews.Select(r => r.DocumentId).Distinct().ToArray();
        var documents = await db.Documents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .Select(x => new { x.Id, x.ClassificationSource, x.DocumentType, x.SchemaName })
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        return reviews
            .Select(r => MonitoringFacts.ToDecided(r,
                documents.TryGetValue(r.DocumentId, out var d) && MonitoringFacts.IsTypeOverridden(d.ClassificationSource),
                documents.TryGetValue(r.DocumentId, out var dc) && MonitoringFacts.IsClassified(dc.DocumentType),
                documents.TryGetValue(r.DocumentId, out var doc) ? doc.SchemaName : null))
            .Where(r => r.DecidedAt >= from && r.DecidedAt < to)
            .ToArray();
    }

    public async Task<IReadOnlyList<ProcessingRunRow>> GetProcessingRunsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var (completed, failed, since) = (MonitoringFacts.JobCompleted, MonitoringFacts.JobFailed, from);
        var rows = await (
                from job in db.ProcessingJobs.AsNoTracking()
                join document in db.Documents.AsNoTracking() on job.DocumentId equals document.Id
                where document.TenantId == tenantId && job.CreatedAtUtc < to
                let done = job.Status == completed || job.Status == failed
                where !done || job.UpdatedAtUtc >= since
                select new { job.DocumentId, document.SchemaName, job.CreatedAtUtc, job.UpdatedAtUtc, Done = done })
            .ToListAsync(cancellationToken);
        return rows.Select(x => new ProcessingRunRow(x.DocumentId, x.SchemaName, x.CreatedAtUtc, x.Done ? x.UpdatedAtUtc : null)).ToArray();
    }

    public async Task<int> CountPendingExportsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var pending = MonitoringFacts.PendingExportStatuses;
        var pendingJobs = await (
                from exportJob in db.ExportJobs.AsNoTracking()
                join document in InSchemas(db.Documents.AsNoTracking(), schemaNames) on exportJob.DocumentId equals document.Id
                where document.TenantId == tenantId && pending.Contains(exportJob.Status)
                select exportJob.Id)
            .CountAsync(cancellationToken);
        // Approved and auto-approved documents have left Review and are in Export even before an export job exists.
        var approvedWithoutJob = await InSchemas(db.Documents.AsNoTracking(), schemaNames)
            .Where(d => d.TenantId == tenantId && (d.Status == DocumentStatus.Completed || d.Status == DocumentStatus.Ready)
                && !db.ExportJobs.Any(j => j.DocumentId == d.Id))
            .CountAsync(cancellationToken);
        return pendingJobs + approvedWithoutJob;
    }

    // Same rule as MonitoringFacts.InSchemas, in SQL: null is all; documents not yet classified are always kept.
    private static IQueryable<DocumentContext> InSchemas(IQueryable<DocumentContext> source, IReadOnlyCollection<string>? schemaNames)
    {
        if (schemaNames is null)
        {
            return source;
        }

        var names = schemaNames.Select(n => n.ToLower()).Distinct().ToArray();
        return source.Where(x => x.SchemaName == null || names.Contains(x.SchemaName.ToLower()));
    }

    public async Task<IReadOnlyList<DocumentEventRow>> GetDocumentEventsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        // The history is a JSON column: only documents changed in the period are read, and only the columns the log shows.
        var rows = await db.Documents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.UpdatedAtUtc >= from)
            .Select(x => new { x.Id, x.DisplayFileName, x.OriginalFileName, x.SchemaName, x.AuditTrail })
            .ToListAsync(cancellationToken);
        return rows
            .SelectMany(x => MonitoringEvents.Select(x.Id, x.DisplayFileName.Length > 0 ? x.DisplayFileName : x.OriginalFileName, x.SchemaName, x.AuditTrail, from, to, actions))
            .ToArray();
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
