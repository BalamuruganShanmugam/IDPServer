using System.Security.Cryptography;
using Bold.IDP.Infrastructure.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using ApplicationDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;
using DomainDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using DomainDocumentStorageService = BoldIdp.Domain.IDocumentStorageService;
using DomainDocumentStorageResult = BoldIdp.Domain.DocumentStorageResult;

namespace Bold.IDP.Infrastructure.Storage;

/// <summary>
/// Upload/processing storage (path based). The returned path is a storage key such as <c>2026/11/{guid}.pdf</c>,
/// valid for every provider, and is what the document records keep in <c>StoragePath</c>.
/// </summary>
public sealed class ObjectStoreDocumentStorageService : ApplicationDocumentStorageService
{
    private readonly IObjectStore _store;
    private readonly string _prefix;

    public ObjectStoreDocumentStorageService(IObjectStore store, IOptions<StorageOptions> options)
    {
        _store = store;
        _prefix = options.Value.Prefix;
    }

    public async Task<string> SaveAsync(IFormFile file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var key = StorageKey.Build(_prefix, DateTimeOffset.UtcNow, Guid.NewGuid(), Path.GetExtension(file.FileName));
        await using var source = file.OpenReadStream();
        await _store.PutAsync(key, source, file.ContentType, cancellationToken);
        return key;
    }

    public async Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default)
    {
        return await _store.OpenReadAsync(storagePath, cancellationToken)
            ?? throw new FileNotFoundException("The requested document could not be found.", storagePath);
    }

    public Task<bool> ExistsAsync(string storagePath, CancellationToken cancellationToken = default) =>
        _store.ExistsAsync(storagePath, cancellationToken);

    public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) =>
        _store.DeleteAsync(storagePath, cancellationToken);
}

/// <summary>
/// Viewer/content storage (document-id based): looks up the document's <c>StoragePath</c> and reads it from the configured
/// object store. Replaces the earlier implementation that could only read local files.
/// </summary>
public sealed class DocumentContentStorageService : DomainDocumentStorageService
{
    private readonly DomainDocumentRepository _documentRepository;
    private readonly IObjectStore _store;
    private readonly string _prefix;

    public DocumentContentStorageService(DomainDocumentRepository documentRepository, IObjectStore store, IOptions<StorageOptions> options)
    {
        _documentRepository = documentRepository;
        _store = store;
        _prefix = options.Value.Prefix;
    }

    public async Task<DomainDocumentStorageResult> SaveAsync(Guid documentId, string fileName, string contentType, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".pdf";
        }

        var now = DateTimeOffset.UtcNow;
        var key = StorageKey.Build(_prefix, now, documentId, extension);

        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        await using (var upload = new MemoryStream(bytes, writable: false))
        {
            await _store.PutAsync(key, upload, contentType, cancellationToken);
        }

        return new DomainDocumentStorageResult
        {
            DocumentId = documentId,
            StoragePath = key,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            FileSize = bytes.LongLength,
            FileHash = hash,
            UploadedAtUtc = now
        };
    }

    public async Task<Stream?> OpenReadAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var path = await GetStoragePathAsync(documentId, cancellationToken);
        return path is null ? null : await _store.OpenReadAsync(path, cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var path = await GetStoragePathAsync(documentId, cancellationToken);
        return path is not null && await _store.DeleteAsync(path, cancellationToken);
    }

    public async Task<bool> FileExistsAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var path = await GetStoragePathAsync(documentId, cancellationToken);
        return path is not null && await _store.ExistsAsync(path, cancellationToken);
    }

    private async Task<string?> GetStoragePathAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetByIdAsync(documentId, cancellationToken);
        return document is null || string.IsNullOrWhiteSpace(document.StoragePath) ? null : document.StoragePath;
    }
}
