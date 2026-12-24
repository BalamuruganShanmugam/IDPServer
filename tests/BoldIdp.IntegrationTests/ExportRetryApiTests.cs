using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ExportRetryApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ExportRetryApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<ExportJob> SeedAsync(bool permanent)
    {
        var now = DateTimeOffset.UtcNow;
        // The export belongs to a document that exists: a retry for a deleted document is refused.
        var doc = new BoldIdp.Domain.DocumentContext { Id = Guid.NewGuid(), OriginalFileName = "inv.pdf", Status = BoldIdp.Domain.DocumentStatus.Completed };
        await _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(doc);
        var job = permanent
            ? ExportJob.CreateFailedPermanent(doc.Id, "s", "m", "1", "d", "corr", "ConnectorFailure", "u", now)
            : ExportJob.CreatePending(doc.Id, "s", "m", "1", "d", "corr", "{}", "h", "u", now);
        if (permanent)
        {
            // A real FailedPermanent job has a snapshot; use the pending factory path then fail it through the state machine.
            job = ExportJob.CreatePending(doc.Id, "s", "m", "1", "d", "corr", "{}", "h", "u", now);
            job.Queue(now);
            for (var i = 0; i < ExportJob.MaximumAttempts; i++)
            {
                job.StartExecution(now);
                if (job.MarkFailed(now, "ConnectorFailure") == ExportStatus.Failed) job.Queue(now);
            }
        }

        await _factory.Services.GetRequiredService<IExportJobRepository>().SaveAsync(job);
        return job;
    }

    private Task<HttpResponseMessage> PostAsync(Guid id, string? permissions)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exports/{id}/retry");
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Tenant-Id", "11111111-1111-1111-1111-111111111111");
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        return _factory.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task Retry_Of_FailedPermanent_Returns_Queued_And_Next_Attempt()
    {
        var job = await SeedAsync(permanent: true);
        var response = await PostAsync(job.Id, "Review.Manage");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var data = body.TryGetProperty("data", out var d) ? d : body;
        Assert.Equal("Queued", data.GetProperty("status").GetString());
        Assert.Equal(4, data.GetProperty("attempt").GetInt32());
    }

    [Fact]
    public async Task Retry_For_A_Deleted_Document_Is_409_And_Says_Why()
    {
        var job = await SeedAsync(permanent: true);
        await _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().DeleteAsync(job.DocumentId);
        var response = await PostAsync(job.Id, "Review.Manage");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("document was deleted", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Retry_Of_Non_Permanent_Export_Is_409()
    {
        var job = await SeedAsync(permanent: false);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(job.Id, "Review.Manage")).StatusCode);
    }

    [Fact]
    public async Task Retry_Of_Unknown_Export_Is_404_And_Needs_Permission()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Guid.NewGuid(), "Review.Manage")).StatusCode);
        var job = await SeedAsync(permanent: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(job.Id, "Review.Read")).StatusCode);
    }
}

public sealed class ExportQueryApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ExportQueryApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private Task<HttpResponseMessage> GetAsync(string url, string? permissions = "Review.Read")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Tenant-Id", "11111111-1111-1111-1111-111111111111");
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        return _factory.CreateClient().SendAsync(request);
    }

    private async Task<(BoldIdp.Domain.DocumentContext Doc, ExportJob Job)> SeedAsync()
    {
        var doc = new BoldIdp.Domain.DocumentContext { Id = Guid.NewGuid(), OriginalFileName = "inv.pdf", Status = BoldIdp.Domain.DocumentStatus.Completed };
        await _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(doc);
        var job = ExportJob.CreatePending(doc.Id, "s", "m", "1", "d", "corr-q", "{\"x\":\"y\"}", "h", "u", DateTimeOffset.UtcNow);
        await _factory.Services.GetRequiredService<IExportJobRepository>().SaveAsync(job);
        return (doc, job);
    }

    private static JsonElement Root(string text) { var b = JsonDocument.Parse(text).RootElement; return b.TryGetProperty("data", out var d) ? d : b; }

    [Fact]
    public async Task Export_Read_Endpoints_Return_Data()
    {
        var (doc, job) = await SeedAsync();

        var list = await GetAsync($"/api/v1/exports?documentId={doc.Id}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(job.Id, Root(await list.Content.ReadAsStringAsync()).GetProperty("items")[0].GetProperty("id").GetGuid());

        var one = await GetAsync($"/api/v1/exports/{job.Id}");
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal("Pending", Root(await one.Content.ReadAsStringAsync()).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"/api/v1/exports/{job.Id}/history")).StatusCode);
        var attempts = await GetAsync($"/api/v1/exports/{job.Id}/attempts");
        Assert.Equal("{\"x\":\"y\"}", Root(await attempts.Content.ReadAsStringAsync()).GetProperty("payloadSnapshot").GetString());

        var status = await GetAsync($"/api/v1/documents/{doc.Id}/export-status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var s = Root(await status.Content.ReadAsStringAsync());
        Assert.Equal("Completed", s.GetProperty("documentStatus").GetString());
        Assert.Equal("Pending", s.GetProperty("exportStatus").GetString());

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/exports/monitoring")).StatusCode);
    }

    [Fact]
    public async Task Unknown_Ids_Are_404_Bad_Filter_Is_400_And_Permission_Is_Required()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/exports/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/exports/{Guid.NewGuid()}/attempts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/documents/{Guid.NewGuid()}/export-status")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("/api/v1/exports?status=bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/exports", permissions: "Review.Work")).StatusCode);
    }
}
