using BoldIdp.Domain;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Extraction results in the database, read and written on every call. The latest extraction of a document is "the" extraction (IDP-EX-004).</summary>
public sealed class DatabaseDocumentExtractionRepository : IDocumentExtractionRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;

    public DatabaseDocumentExtractionRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    public async Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
    {
        Normalize(extraction, generateId: true);
        await UpsertAsync(extraction, cancellationToken);
        return extraction;
    }

    public async Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        if (!await db.DocumentExtractions.AnyAsync(x => x.Id == extraction.Id, cancellationToken))
        {
            return null;
        }

        Normalize(extraction, generateId: false);
        await UpsertAsync(extraction, cancellationToken);
        return extraction;
    }

    public async Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return InOrder(await db.DocumentExtractions.AsNoTracking()
            .Where(x => x.DocumentId == documentId)
            .OrderByDescending(x => x.ExtractedAtUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken));
    }

    public async Task<int> DeleteByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        // Fields are configured to cascade-delete with their extraction.
        var extractions = await db.DocumentExtractions.Where(x => x.DocumentId == documentId).ToListAsync(cancellationToken);
        if (extractions.Count == 0) return 0;
        db.DocumentExtractions.RemoveRange(extractions);
        await db.SaveChangesAsync(cancellationToken);
        return extractions.Count;
    }

    public async Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return InOrder(await db.DocumentExtractions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == extractionId, cancellationToken));
    }

    public async Task<DocumentExtractionField?> GetFieldAsync(Guid extractionId, Guid fieldId, CancellationToken cancellationToken = default)
    {
        var extraction = await GetExtractionAsync(extractionId, cancellationToken);
        return extraction?.Fields.FirstOrDefault(field => field.Id == fieldId);
    }

    public async Task<DocumentExtractionField?> UpdateValidationStatusAsync(Guid extractionId, Guid fieldId, string validationStatus, CancellationToken cancellationToken = default)
    {
        var extraction = await GetExtractionAsync(extractionId, cancellationToken);
        var field = extraction?.Fields.FirstOrDefault(item => item.Id == fieldId);
        if (field is null)
        {
            return null;
        }

        field.ValidationStatus = validationStatus;
        await UpsertAsync(extraction!, cancellationToken);
        return field;
    }

    public async Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var extraction = await GetByDocumentIdAsync(documentId, cancellationToken);
        if (extraction is null)
        {
            return Array.Empty<FieldHighlight>();
        }

        return extraction.Fields
            .Select(field => new FieldHighlight
            {
                FieldId = field.Id,
                FieldName = field.FieldName,
                PageNumber = field.PageNumber ?? 0,
                LocationMetadata = field.LocationMetadata ?? string.Empty,
                Source = field.Source,
                Confidence = field.Confidence,
                DocumentType = extraction.DocumentType
            })
            .ToArray();
    }

    // The table returns its rows in no fixed order.
    private static DocumentExtraction? InOrder(DocumentExtraction? extraction)
    {
        if (extraction is not null) extraction.Fields = ExtractionFieldOrder.Sort(extraction.Fields);
        return extraction;
    }

    private static void Normalize(DocumentExtraction extraction, bool generateId)
    {
        if (generateId)
        {
            extraction.Id = extraction.Id == Guid.Empty ? Guid.NewGuid() : extraction.Id;
        }

        extraction.Fields = extraction.Fields.Select(field =>
        {
            field.ExtractionId = extraction.Id;
            field.Id = field.Id == Guid.Empty ? Guid.NewGuid() : field.Id;
            field.CreatedAtUtc = field.CreatedAtUtc == default ? DateTime.UtcNow : field.CreatedAtUtc;
            return field;
        }).ToList();
        // An extraction stored before the order was recorded stays without one: its order is worked out when it is read, never stored as if it were known.
        if (generateId || extraction.Fields.Any(f => f.Position is not null)) ExtractionFieldOrder.Number(extraction.Fields);
    }

    private async Task UpsertAsync(DocumentExtraction extraction, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.DocumentExtractions.FirstOrDefaultAsync(x => x.Id == extraction.Id, cancellationToken);
        if (stored is null)
        {
            db.DocumentExtractions.Add(extraction);
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return;
        }

        // Replace the stored values and field list with the caller's (fields not in the new list are removed).
        db.Entry(stored).CurrentValues.SetValues(extraction);
        stored.ResultMetadata = extraction.ResultMetadata;
        var incoming = extraction.Fields.ToDictionary(f => f.Id);
        foreach (var field in stored.Fields.Where(f => !incoming.ContainsKey(f.Id)).ToList())
        {
            stored.Fields.Remove(field);
            db.Remove(field);
        }

        foreach (var field in extraction.Fields)
        {
            var existing = stored.Fields.FirstOrDefault(f => f.Id == field.Id);
            if (existing is null)
            {
                stored.Fields.Add(new DocumentExtractionField { Id = field.Id, ExtractionId = stored.Id });
                existing = stored.Fields[^1];
            }

            db.Entry(existing).CurrentValues.SetValues(field);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }

}
