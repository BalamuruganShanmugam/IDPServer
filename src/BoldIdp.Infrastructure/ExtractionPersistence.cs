using System.Collections.Concurrent;
using System.Text.Json;
using BoldIdp.Domain;
using BoldIdp.SharedKernel;

namespace BoldIdp.Infrastructure;

public sealed class InMemoryDocumentExtractionRepository : IDocumentExtractionRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, DocumentExtraction> _extractions = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "document-extraction";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(DocumentExtraction);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _extractions.Values.Select(extraction => new BoldIdp.Infrastructure.Persistence.PersistentItem(extraction.Id.ToString("D"), null, extraction)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var extraction in items.Select(item => item.Entity).OfType<DocumentExtraction>())
        {
            _extractions[extraction.Id] = extraction;
        }
    }
    private readonly Lazy<Task> _initialization;
    private readonly IDocumentRepository _documentRepository;

    public InMemoryDocumentExtractionRepository(IDocumentRepository documentRepository)
    {
        _documentRepository = documentRepository;
        _initialization = new Lazy<Task>(InitializeAsync);
    }

    public Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
    {
        return CreateExtractionCoreAsync(extraction, cancellationToken);
    }

    private async Task<DocumentExtraction> CreateExtractionCoreAsync(DocumentExtraction extraction, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);
        extraction.Id = extraction.Id == Guid.Empty ? Guid.NewGuid() : extraction.Id;
        extraction.Fields = extraction.Fields.Select(field =>
        {
            field.ExtractionId = extraction.Id;
            field.Id = field.Id == Guid.Empty ? Guid.NewGuid() : field.Id;
            field.CreatedAtUtc = field.CreatedAtUtc == default ? DateTime.UtcNow : field.CreatedAtUtc;
            return field;
        }).ToList();

        _extractions[extraction.Id] = extraction;
        return extraction;
    }

    public Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
    {
        return UpdateExtractionCoreAsync(extraction, cancellationToken);
    }

    private async Task<DocumentExtraction?> UpdateExtractionCoreAsync(DocumentExtraction extraction, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);
        if (!_extractions.ContainsKey(extraction.Id))
        {
            return null;
        }

        extraction.Fields = extraction.Fields.Select(field =>
        {
            field.ExtractionId = extraction.Id;
            field.Id = field.Id == Guid.Empty ? Guid.NewGuid() : field.Id;
            field.CreatedAtUtc = field.CreatedAtUtc == default ? DateTime.UtcNow : field.CreatedAtUtc;
            return field;
        }).ToList();

        _extractions[extraction.Id] = extraction;
        return extraction;
    }

    public async Task<int> DeleteByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var removed = 0;
        foreach (var id in _extractions.Values.Where(x => x.DocumentId == documentId).Select(x => x.Id).ToArray())
        {
            if (_extractions.TryRemove(id, out _)) removed++;
        }

        return removed;
    }

    public Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        return GetByDocumentIdCoreAsync(documentId, cancellationToken);
    }

    private async Task<DocumentExtraction?> GetByDocumentIdCoreAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);
        // IDP-EX-004: a re-run adds a new extraction for the same document, so "the" extraction is the latest one. Ordering by extraction time, then by
        // id, gives the same answer for the same data no matter how the dictionary happens to enumerate.
        return _extractions.Values
            .Where(x => x.DocumentId == documentId)
            .OrderByDescending(x => x.ExtractedAtUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();
    }

    public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default)
    {
        return GetExtractionCoreAsync(extractionId, cancellationToken);
    }

    private async Task<DocumentExtraction?> GetExtractionCoreAsync(Guid extractionId, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);
        _extractions.TryGetValue(extractionId, out var extraction);
        return extraction;
    }

    public void Clear()
    {
        _extractions.Clear();
    }

    private async Task InitializeAsync()
    {
        var documents = await _documentRepository.GetAllAsync();
        foreach (var document in documents)
        {
            // Skip documents without results, and documents whose extraction was restored from the database (it keeps its id,
            // which reviews reference; a rebuilt copy would get a new id).
            if (document.ExtractionResult is null || _extractions.Values.Any(existing => existing.DocumentId == document.Id))
            {
                continue;
            }

            var extraction = ExtractionPersistenceMapper.ToDocumentExtraction(document);
            _extractions[extraction.Id] = extraction;
        }
    }

    private Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return _initialization.Value;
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
        _extractions[extraction!.Id] = extraction;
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
}

public sealed class ExtractionStorageService : IExtractionStorageService
{
    private readonly IDocumentExtractionRepository _repository;
    private readonly IDocumentRepository _documentRepository;

    public ExtractionStorageService(IDocumentExtractionRepository repository, IDocumentRepository documentRepository)
    {
        _repository = repository;
        _documentRepository = documentRepository;
    }

    public async Task<DocumentExtraction> SaveExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
    {
        var existing = await _repository.GetExtractionAsync(extraction.Id, cancellationToken);
        var saved = existing is null
            ? await _repository.CreateExtractionAsync(extraction, cancellationToken)
            : await _repository.UpdateExtractionAsync(extraction, cancellationToken) ?? extraction;

        var document = await _documentRepository.GetByIdAsync(saved.DocumentId, cancellationToken);
        if (document is not null)
        {
            document.ExtractionResult = ExtractionPersistenceMapper.ToExtractionResult(saved);
            document.CurrentStage = ProcessingStage.ExtractionCompleted;
            document.Progress = Math.Max(document.Progress, 85);
            document.AddAudit("ExtractionPersisted");
            await _documentRepository.UpsertAsync(document, cancellationToken);
        }

        return saved;
    }

    public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default)
    {
        return _repository.GetExtractionAsync(extractionId, cancellationToken);
    }

    public Task<DocumentExtraction?> GetExtractionByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        return _repository.GetByDocumentIdAsync(documentId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var highlights = await _repository.GetHighlightsAsync(documentId, cancellationToken);
        return highlights;
    }
}

