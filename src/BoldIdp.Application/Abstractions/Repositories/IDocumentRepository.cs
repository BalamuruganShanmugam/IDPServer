using BoldIdp.Domain.Documents;

namespace BoldIdp.Application.Abstractions.Repositories;

public interface IDocumentRepository
{
    Task SaveAsync(
        Document document,
        CancellationToken cancellationToken = default);

    Task<Document?> GetAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<Document>>
        GetAllAsync(
            CancellationToken cancellationToken = default);

    Task UpdateAsync(
        Document document,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);

    /// <summary>Removes the record of the uploaded file (its name, size and storage path). Nothing happens when there is none.</summary>
    Task DeleteAsync(
        Guid documentId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document store cannot delete documents.");
}
