using BoldIdp.Domain;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Documents: every plain value is a column; the OCR/extraction/classification results, the review fields and the audit trail are JSON
/// columns. The file bytes are never stored here (they live in file storage). Read and written on every call (no in-process copy).
/// </summary>
public sealed class DatabaseDocumentRepository : IDocumentRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseDocumentRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Documents.AsNoTracking().OrderByDescending(x => x.UploadedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<bool> AnyForSchemaAsync(string schemaName, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var name = schemaName.ToLower();
        return await db.Documents.AsNoTracking().AnyAsync(x => x.SchemaName != null && x.SchemaName.ToLower() == name, cancellationToken);
    }

    public async Task<DocumentCounts> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var byStatus = await db.Documents.AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var byStage = await db.Documents.AsNoTracking().GroupBy(x => x.CurrentStage).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        return new DocumentCounts(byStatus.ToDictionary(row => row.Key, row => row.Count), byStage.ToDictionary(row => row.Key, row => row.Count));
    }

    public async Task<IReadOnlyCollection<DocumentContext>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Documents.AsNoTracking().OrderByDescending(x => x.UploadedAtUtc).Take(Math.Max(limit, 0)).ToListAsync(cancellationToken);
    }

    public async Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.Documents.FirstOrDefaultAsync(x => x.Id == document.Id, cancellationToken);
        if (stored is null)
        {
            db.Documents.Add(document);
        }
        else
        {
            // Copy every value onto the stored row. The nested parts are compared as JSON, so only parts that changed are written.
            var entry = db.Entry(stored);
            entry.CurrentValues.SetValues(document);
            entry.Property(x => x.OcrResult).CurrentValue = document.OcrResult;
            entry.Property(x => x.ExtractionResult).CurrentValue = document.ExtractionResult;
            entry.Property(x => x.ClassificationResult).CurrentValue = document.ClassificationResult;
            entry.Property(x => x.ReviewAssignment).CurrentValue = document.ReviewAssignment;
            entry.Property(x => x.ReviewFields).CurrentValue = document.ReviewFields;
            entry.Property(x => x.AuditTrail).CurrentValue = document.AuditTrail;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.Documents.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (stored is null) return false;
        db.Documents.Remove(stored);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
