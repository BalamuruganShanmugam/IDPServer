using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Append-only audit store in the database. The sequence is a database identity, so it stays unique and ordered across instances.</summary>
public sealed class DatabaseReviewAuditRepository : IReviewAuditRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseReviewAuditRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id;
        var stored = entry with { Id = id, Metadata = new Dictionary<string, string>(entry.Metadata ?? new Dictionary<string, string>()) };

        await using var db = await OpenAsync(cancellationToken);
        if (await db.ReviewAudits.AnyAsync(x => x.Id == id, cancellationToken))
        {
            throw new InvalidOperationException($"Audit entry '{id}' already exists.");
        }

        var row = new ReviewAuditRow
        {
            Id = id,
            TenantId = stored.TenantId,
            ReviewId = stored.ReviewId,
            EventType = stored.EventType,
            UserId = stored.UserId,
            FieldId = stored.FieldId,
            OccurredAt = stored.OccurredAt,
            Signature = stored.Signature,
            SignatureKeyId = stored.SignatureKeyId,
            MetadataJson = System.Text.Json.JsonSerializer.Serialize(stored.Metadata)
        };
        db.ReviewAudits.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            throw new InvalidOperationException($"Audit entry '{id}' already exists.", exception);
        }

        return stored with { Sequence = row.Sequence };
    }

    public Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default) =>
        GetAuditEntriesAsync(tenantId, new ReviewAuditQuery(ReviewId: reviewId), cancellationToken);

    public async Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var db = await OpenAsync(cancellationToken);
        IQueryable<ReviewAuditRow> rows = Filter(db, tenantId, query).OrderBy(x => x.OccurredAt).ThenBy(x => x.Sequence);
        if (query.Skip is > 0)
        {
            rows = rows.Skip(query.Skip.Value);
        }

        if (query.Take is { } take)
        {
            rows = rows.Take(take);
        }

        var list = await rows.AsNoTracking().ToListAsync(cancellationToken);
        return list.Select(Read).ToArray();
    }

    public async Task<int> CountAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var db = await OpenAsync(cancellationToken);
        return await Filter(db, tenantId, query).CountAsync(cancellationToken);
    }

    private static IQueryable<ReviewAuditRow> Filter(BoldIdpDbContext db, Guid tenantId, ReviewAuditQuery query)
    {
        var rows = db.ReviewAudits.Where(x => x.TenantId == tenantId);
        if (query.ReviewId is { } reviewId) rows = rows.Where(x => x.ReviewId == reviewId);
        if (query.EventType is { } eventType) rows = rows.Where(x => x.EventType == eventType);
        if (query.UserId is { } userId) rows = rows.Where(x => x.UserId == userId);
        if (query.FieldId is { } fieldId) rows = rows.Where(x => x.FieldId == fieldId);
        if (query.From is { } from) rows = rows.Where(x => x.OccurredAt >= from);
        if (query.To is { } to) rows = rows.Where(x => x.OccurredAt <= to);
        return rows;
    }

    private static ReviewAudit Read(ReviewAuditRow row) => new(
        row.Id, row.ReviewId, row.TenantId, row.EventType, row.UserId,
        DateTime.SpecifyKind(row.OccurredAt, DateTimeKind.Utc),
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(row.MetadataJson) ?? new Dictionary<string, string>())
    {
        Sequence = row.Sequence,
        FieldId = row.FieldId,
        Signature = row.Signature,
        SignatureKeyId = row.SignatureKeyId
    };

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
