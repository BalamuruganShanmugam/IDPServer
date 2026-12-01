using Microsoft.AspNetCore.Http;

namespace Bold.IDP.Application.Abstractions.Storage;

public interface IDocumentStorageService
{
    Task<string> SaveAsync(
        IFormFile file,
        CancellationToken cancellationToken = default);

    Task<Stream> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string storagePath,
        CancellationToken cancellationToken = default);
}
