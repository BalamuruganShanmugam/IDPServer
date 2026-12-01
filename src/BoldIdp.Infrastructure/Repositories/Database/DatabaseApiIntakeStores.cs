using System.Text.Json;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Domain.ApiIntake;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

internal static class ApiIntakeDbTime
{
    public static DateTimeOffset FromUtc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public sealed class DatabaseApiSourceRepository : IApiSourceRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseApiSourceRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(ApiSource source, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var snapshot = source.ToSnapshot();
        var row = await db.ApiSources.FirstOrDefaultAsync(x => x.Id == source.Id, cancellationToken);
        if (row is null)
        {
            row = new ApiSourceRow { Id = source.Id };
            db.ApiSources.Add(row);
        }

        row.TenantId = snapshot.TenantId;
        row.PublicId = snapshot.PublicId;
        row.Name = snapshot.Name;
        row.Payload = JsonSerializer.Serialize(snapshot, Json);
        row.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ApiSource?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.ApiSources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<ApiSource?> FindByPublicIdAsync(string publicId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.ApiSources.AsNoTracking().FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<IReadOnlyList<ApiSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var rows = await db.ApiSources.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(cancellationToken);
        return rows.Select(Map).OrderBy(s => s.CreatedOn).ToArray();
    }

    public async Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.ApiSources.Where(x => x.Id == id && x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    private static ApiSource Map(ApiSourceRow row) =>
        ApiSource.FromSnapshot(JsonSerializer.Deserialize<ApiSourceSnapshot>(row.Payload, Json)
            ?? throw new InvalidOperationException($"API source {row.Id} could not be read."));
}

public sealed class DatabaseApiRequestLog : IApiRequestLog
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseApiRequestLog(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task AddAsync(ApiRequestRecord record, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.ApiRequests.Add(new ApiRequestRow
        {
            Id = record.Id,
            TenantId = record.TenantId,
            SourceId = record.SourceId,
            OccurredAtUtc = record.OccurredOn.UtcDateTime,
            ResultCode = record.ResultCode,
            HttpStatus = record.HttpStatus,
            FileName = record.FileName,
            ExternalReference = record.ExternalReference,
            DocumentId = record.DocumentId,
            Pages = record.Pages,
            CallerIp = record.CallerIp
        });
        await db.SaveChangesAsync(cancellationToken);

        var cutoff = record.OccurredOn.UtcDateTime.AddDays(-ApiIntakeRules.RequestLogDays);
        await db.ApiRequests.Where(x => x.SourceId == record.SourceId && x.OccurredAtUtc < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ApiRequestRecord>> ListAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var take = Math.Clamp(limit, 1, ApiIntakeRules.MaxActivityRows);
        var rows = await db.ApiRequests.AsNoTracking().Where(x => x.SourceId == sourceId).OrderByDescending(x => x.Sequence).Take(take).ToListAsync(cancellationToken);
        return rows.Select(Map).ToArray();
    }

    public async Task<ApiSourceCounts> CountAsync(Guid sourceId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var day = now.UtcDateTime.AddDays(-1);
        var week = now.UtcDateTime.AddDays(-7);
        var mine = db.ApiRequests.AsNoTracking().Where(x => x.SourceId == sourceId);
        var accepted24 = await mine.CountAsync(x => x.ResultCode == "Accepted" && x.OccurredAtUtc > day, cancellationToken);
        var rejected24 = await mine.CountAsync(x => x.HttpStatus >= 400 && x.OccurredAtUtc > day, cancellationToken);
        var accepted7 = await mine.CountAsync(x => x.ResultCode == "Accepted" && x.OccurredAtUtc > week, cancellationToken);
        var last = await mine.Where(x => x.ResultCode == "Accepted").MaxAsync(x => (DateTime?)x.OccurredAtUtc, cancellationToken);
        return new ApiSourceCounts(accepted24, rejected24, accepted7, last is null ? null : ApiIntakeDbTime.FromUtc(last.Value));
    }

    public async Task<ApiRequestRecord?> FindAcceptedAsync(Guid sourceId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.ApiRequests.AsNoTracking()
            .Where(x => x.SourceId == sourceId && x.DocumentId == documentId && x.ResultCode == "Accepted")
            .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<ApiRequestRecord?> LastRejectedAsync(Guid sourceId, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.ApiRequests.AsNoTracking()
            .Where(x => x.SourceId == sourceId && x.HttpStatus >= 400)
            .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<int> SumAcceptedPagesAsync(Guid tenantId, DateTimeOffset fromInclusive, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var from = fromInclusive.UtcDateTime;
        return await db.ApiRequests.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ResultCode == "Accepted" && x.OccurredAtUtc >= from)
            .SumAsync(x => (int?)x.Pages, cancellationToken) ?? 0;
    }

    private static ApiRequestRecord Map(ApiRequestRow x) => new(
        x.Id, x.TenantId, x.SourceId, ApiIntakeDbTime.FromUtc(x.OccurredAtUtc), x.ResultCode, x.HttpStatus, x.FileName, x.ExternalReference, x.DocumentId, x.Pages, x.CallerIp);
}

public sealed class DatabaseApiIdempotencyStore : IApiIdempotencyStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseApiIdempotencyStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<ApiIdempotencyEntry?> GetAsync(Guid sourceId, string key, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var cutoff = now.UtcDateTime.AddDays(-ApiIntakeRules.IdempotencyDays);
        var row = await db.ApiIdempotency.AsNoTracking()
            .FirstOrDefaultAsync(x => x.SourceId == sourceId && x.IdempotencyKey == key && x.CreatedAtUtc > cutoff, cancellationToken);
        return row is null ? null : new ApiIdempotencyEntry(row.SourceId, row.IdempotencyKey, row.FileSha256, row.DocumentId, row.ResponseJson, ApiIntakeDbTime.FromUtc(row.CreatedAtUtc));
    }

    public async Task<bool> TryAddAsync(ApiIdempotencyEntry entry, CancellationToken cancellationToken = default)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var cutoff = entry.CreatedOn.UtcDateTime.AddDays(-ApiIntakeRules.IdempotencyDays);
        await db.ApiIdempotency.Where(x => x.SourceId == entry.SourceId && x.CreatedAtUtc <= cutoff).ExecuteDeleteAsync(cancellationToken);
        if (await db.ApiIdempotency.AnyAsync(x => x.SourceId == entry.SourceId && x.IdempotencyKey == entry.Key, cancellationToken))
        {
            return false;
        }

        db.ApiIdempotency.Add(new ApiIdempotencyRow
        {
            SourceId = entry.SourceId,
            IdempotencyKey = entry.Key,
            FileSha256 = entry.FileSha256,
            DocumentId = entry.DocumentId,
            ResponseJson = entry.ResponseJson,
            CreatedAtUtc = entry.CreatedOn.UtcDateTime
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another request with the same key won the race.
            return false;
        }
    }
}
