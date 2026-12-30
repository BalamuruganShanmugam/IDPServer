using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Documents;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Uploaded-file records, one real column per property. Read and written on every call (no in-process copy).</summary>
public sealed class DatabaseDocumentRecordRepository : IDocumentRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseDocumentRecordRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public Task SaveAsync(Document document, CancellationToken cancellationToken = default) => UpsertAsync(document, cancellationToken);

    public Task UpdateAsync(Document document, CancellationToken cancellationToken = default) => UpsertAsync(document, cancellationToken);

    public async Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.DocumentRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<Document>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.DocumentRecords.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<bool> ExistsAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.DocumentRecords.AnyAsync(x => x.Id == documentId, cancellationToken);
    }

    public async Task DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.DocumentRecords.Where(x => x.Id == documentId).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task UpsertAsync(Document document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.DocumentRecords.FirstOrDefaultAsync(x => x.Id == document.Id, cancellationToken);
        if (stored is null)
        {
            db.DocumentRecords.Add(document);
        }
        else
        {
            db.Entry(stored).CurrentValues.SetValues(document);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
