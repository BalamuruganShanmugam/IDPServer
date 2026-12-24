using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class LifecycleApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public LifecycleApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<Guid> UploadAsync()
    {
        var client = _factory.CreateClient();
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(new MemoryStream(SamplePdf.WithText("Invoice Number: INV-9\nTotal Amount: 42\nTax Amount: 2")));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "lifecycle.pdf");
        var upload = await client.PostAsync("/api/v1/documents/upload", content);
        Assert.True(upload.StatusCode == HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        return Guid.Parse(JsonDocument.Parse(await upload.Content.ReadAsStringAsync()).RootElement.GetProperty("documentId").GetString()!);
    }

    private async Task<DocumentContext> WaitForAsync(Guid id, Func<DocumentContext, bool> done)
    {
        var repo = _factory.Services.GetRequiredService<IDocumentRepository>();
        DocumentContext? doc = null;
        // Up to 60 seconds: reading the first PDF of a run loads the PDF library, which is slow on a busy machine.
        for (var i = 0; i < 600; i++)
        {
            doc = await repo.GetByIdAsync(id);
            if (doc is not null && done(doc)) return doc;
            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException($"Timed out; last status {doc?.Status}.");
    }

    [Fact]
    public async Task Upload_Moves_Through_Processing_To_Ready_Or_ReviewRequired_With_Metadata_Persisted()
    {
        var id = await UploadAsync();
        var doc = await WaitForAsync(id, d => d.Status is DocumentStatus.Ready or DocumentStatus.ReviewRequired or DocumentStatus.Failed);
        Assert.Contains(doc.Status, new[] { DocumentStatus.Ready, DocumentStatus.ReviewRequired });
        Assert.False(string.IsNullOrWhiteSpace(doc.DocumentType));
        Assert.NotNull(doc.ClassificationConfidence);
        Assert.False(string.IsNullOrWhiteSpace(doc.SchemaName));
        Assert.False(string.IsNullOrWhiteSpace(doc.SchemaVersion));
    }

    [Fact]
    public async Task Missing_Metadata_Blocks_Ready_And_Is_Recorded()
    {
        var doc = new DocumentContext { Status = DocumentStatus.Processing, SchemaName = null };
        var ex = Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(DocumentStatus.Ready));
        Assert.True(ex.MetadataNotReady);
        Assert.Equal(DocumentStatus.Processing, doc.Status);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Archived_Document_Rejects_Classification_Override_With_Conflict_And_Stays_Archived()
    {
        var id = await UploadAsync();
        var doc = await WaitForAsync(id, d => d.Status is DocumentStatus.Ready or DocumentStatus.ReviewRequired);
        doc.TransitionTo(DocumentStatus.Completed);
        doc.TransitionTo(DocumentStatus.Archived);
        await _factory.Services.GetRequiredService<IDocumentRepository>().UpsertAsync(doc);

        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync($"/api/v1/documents/{id}/classification/override", new { documentType = "Passport", reason = "x" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(DocumentStatus.Archived, (await _factory.Services.GetRequiredService<IDocumentRepository>().GetByIdAsync(id))!.Status);
    }

    [Fact]
    public async Task An_Override_Without_A_Reason_Is_A_Bad_Request_With_A_Clear_Message()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync($"/api/v1/documents/{Guid.NewGuid()}/classification/override", new { documentType = "Passport" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Give a reason for changing the type.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task History_Endpoint_Returns_Classification_Schema_And_Status_Events_As_Workflow()
    {
        var id = await UploadAsync();
        await WaitForAsync(id, d => d.Status is DocumentStatus.Ready or DocumentStatus.ReviewRequired or DocumentStatus.Failed);

        var client = _factory.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/documents/{id}/history"));
        var events = json.RootElement.EnumerateArray().ToList();
        string Type(JsonElement e) => e.GetProperty("eventType").GetString()!;

        var classified = Assert.Single(events, e => Type(e) == HistoryEventTypes.ClassificationCompleted);
        var schema = Assert.Single(events, e => Type(e) == HistoryEventTypes.SchemaAssigned);
        Assert.Equal("Workflow", classified.GetProperty("category").GetString());
        Assert.Equal("Workflow", schema.GetProperty("category").GetString());
        Assert.True(classified.GetProperty("additionalMetadata").TryGetProperty("classificationSource", out _));
        Assert.Equal("1.0", schema.GetProperty("additionalMetadata").GetProperty("schemaVersion").GetString());

        var changes = events.Where(e => Type(e) == HistoryEventTypes.DocumentStatusChanged).ToList();
        Assert.NotEmpty(changes);
        Assert.All(changes, e => Assert.Equal("Workflow", e.GetProperty("category").GetString()));
        Assert.Contains(changes, e => e.GetProperty("additionalMetadata").GetProperty("from").GetString() == "Processing");

        // Export still serialises the new event types.
        var export = await client.GetAsync($"/api/v1/documents/{id}/history/export/json");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Contains(HistoryEventTypes.SchemaAssigned, await export.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Repository_Endpoints_Return_Persisted_Metadata_With_Schema_Alias_And_Archived_Filter()
    {
        var id = await UploadAsync();
        var doc = await WaitForAsync(id, d => d.Status is DocumentStatus.Ready or DocumentStatus.ReviewRequired);
        var client = _factory.CreateClient();

        using var detail = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/documents/{id}"));
        var d = detail.RootElement.GetProperty("data");
        Assert.Equal(doc.DocumentType, d.GetProperty("documentType").GetString());
        Assert.Equal(doc.SchemaName, d.GetProperty("schemaName").GetString());
        Assert.Equal(doc.SchemaVersion, d.GetProperty("schemaVersion").GetString());
        Assert.Equal(doc.SchemaName, d.GetProperty("schema").GetString());
        Assert.Equal(doc.ClassificationConfidence!.Value, d.GetProperty("classificationConfidence").GetDecimal());

        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/v1/documents"));
        var item = list.RootElement.GetProperty("data").EnumerateArray().Single(x => x.GetProperty("documentId").GetString() == id.ToString());
        Assert.Equal(doc.SchemaName, item.GetProperty("schemaName").GetString());
        Assert.Equal(doc.SchemaVersion, item.GetProperty("schemaVersion").GetString());

        doc.TransitionTo(DocumentStatus.Completed);
        doc.TransitionTo(DocumentStatus.Archived);
        await _factory.Services.GetRequiredService<IDocumentRepository>().UpsertAsync(doc);
        using var archived = JsonDocument.Parse(await client.GetStringAsync("/api/v1/documents?status=Archived"));
        Assert.Contains(archived.RootElement.GetProperty("data").EnumerateArray(), x => x.GetProperty("documentId").GetString() == id.ToString());
        using var processing = JsonDocument.Parse(await client.GetStringAsync("/api/v1/documents?status=Processing"));
        Assert.DoesNotContain(processing.RootElement.GetProperty("data").EnumerateArray(), x => x.GetProperty("documentId").GetString() == id.ToString());
    }
}
