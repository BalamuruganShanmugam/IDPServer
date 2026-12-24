using BoldIdp.Api.Middlewares;
using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;

namespace BoldIdp.UnitTests;

/// <summary>A browser that goes away is not a server fault, and never leaves a half-registered upload.</summary>
public sealed class ClientDisconnectTests
{
    [Theory]
    [InlineData("/api/v1/documents", true, 499)]
    [InlineData("/api/v1/reviews", true, 499)]
    [InlineData("/api/v1/documents", false, 500)]
    public async Task Only_a_cancellation_by_the_client_is_reported_as_client_closed(string path, bool clientGone, int expected)
    {
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(clientGone) };
        context.Request.Path = path;
        RequestDelegate fail = _ => throw new OperationCanceledException();
        var review = new ReviewProblemDetailsMiddleware(fail, NullLogger<ReviewProblemDetailsMiddleware>.Instance);

        await new GlobalExceptionMiddleware(review.InvokeAsync, NullLogger<GlobalExceptionMiddleware>.Instance).InvokeAsync(context);

        Assert.Equal(expected, context.Response.StatusCode);
    }

    [Fact]
    public async Task An_upload_is_fully_registered_when_the_client_disconnects_after_the_file_is_stored()
    {
        using var client = new CancellationTokenSource();
        var jobs = new CheckingJobs();
        var legacy = new CheckingDocuments();
        var handler = new UploadDocumentCommandHandler(new InMemoryDocumentRepository(), jobs, new Bold.IDP.Infrastructure.Queues.InMemory.InMemoryBackgroundJobQueue(),
            new DisconnectAfterSave(client), legacy, new DefaultTenantProvider());

        var response = await handler.Handle(new UploadDocumentCommand(new UploadDocumentRequest { FileName = "a.pdf", ContentType = "application/pdf", ContentBytes = [1, 2, 3] }), client.Token);

        Assert.True(client.IsCancellationRequested);
        Assert.NotNull(legacy.Saved);
        Assert.Equal(response.DocumentId, jobs.Saved!.DocumentId);
    }

    private sealed class DisconnectAfterSave(CancellationTokenSource client) : IDocumentStorageService
    {
        public Task<string> SaveAsync(IFormFile file, CancellationToken cancellationToken = default)
        {
            client.Cancel();
            return Task.FromResult("documents/a.pdf");
        }

        public Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string storagePath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // Like a database, these refuse to write once the token they are given is cancelled.
    private sealed class CheckingDocuments : BoldIdp.Domain.IDocumentRepository
    {
        public DocumentContext? Saved;
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Saved);
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>([]);
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saved = document;
            return Task.CompletedTask;
        }
    }

    private sealed class CheckingJobs : BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository
    {
        public BoldIdp.Domain.Processing.DocumentProcessingJob? Saved;
        public Task SaveAsync(BoldIdp.Domain.Processing.DocumentProcessingJob job, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saved = job;
            return Task.CompletedTask;
        }

        public Task<BoldIdp.Domain.Processing.DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult(Saved);
        public Task UpdateAsync(BoldIdp.Domain.Processing.DocumentProcessingJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyCollection<BoldIdp.Domain.Processing.DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<BoldIdp.Domain.Processing.DocumentProcessingJob>>([]);
        public Task<IReadOnlyCollection<BoldIdp.Domain.Processing.DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<BoldIdp.Domain.Processing.DocumentProcessingJob>>([]);
    }
}
