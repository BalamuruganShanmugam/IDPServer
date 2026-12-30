using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Documents;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

public sealed class InMemoryDocumentRepository : IDocumentRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, Document> _documents = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "document";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(Document);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _documents.Values.Select(document => new BoldIdp.Infrastructure.Persistence.PersistentItem(document.Id.ToString("D"), null, document)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var document in items.Select(item => item.Entity).OfType<Document>())
        {
            _documents[document.Id] = document;
        }
    }

    public Task SaveAsync(Document document, CancellationToken cancellationToken = default)
    {
        _documents[document.Id] = document;
        return Task.CompletedTask;
    }

    public Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        _documents.TryGetValue(documentId, out var document);
        return Task.FromResult(document);
    }

    public Task<IReadOnlyCollection<Document>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<Document> documents = _documents.Values.ToArray();
        return Task.FromResult(documents);
    }

    public Task UpdateAsync(Document document, CancellationToken cancellationToken = default)
    {
        _documents[document.Id] = document;
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_documents.ContainsKey(documentId));
    }

    public Task DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        _documents.TryRemove(documentId, out _);
        return Task.CompletedTask;
    }
}
