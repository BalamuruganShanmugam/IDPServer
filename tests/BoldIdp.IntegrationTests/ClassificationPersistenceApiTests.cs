using System.Net;
using System.Text.Json;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ClassificationPersistenceApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ClassificationPersistenceApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Upload_Persists_Classification_And_Read_Returns_Persisted_Type_Without_Reclassifying()
    {
        var client = _factory.CreateClient();
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(new MemoryStream(SamplePdf.WithText("Invoice Number: INV-9\nTotal Amount: 42\nTax Amount: 2")));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "passport.pdf");
        var upload = await client.PostAsync("/api/v1/documents/upload", content);
        Assert.True(upload.StatusCode == HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var id = Guid.Parse(JsonDocument.Parse(await upload.Content.ReadAsStringAsync()).RootElement.GetProperty("documentId").GetString()!);

        var stored = await WaitForClassificationAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("Invoice", stored!.DocumentType);
        Assert.InRange(stored.ClassificationConfidence!.Value, 0m, 1m);
        Assert.Equal("Engine", stored.ClassificationSource);
        Assert.NotNull(stored.ClassificationTimestamp);

        // Change the file-derived inputs and the classification record: reads must still return the persisted field.
        stored.DisplayFileName = "receipt.png";
        stored.FileName = "receipt.png";
        stored.ContentType = "image/png";
        stored.ClassificationResult = null;
        stored.DocumentType = "Tax Document";

        var read = await client.GetAsync($"/api/v1/documents/{id}");
        Assert.True(read.StatusCode == HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert.Contains("Tax Document", json.RootElement.GetRawText());
        Assert.DoesNotContain("\"Invoice\"", json.RootElement.GetRawText());
    }

    [Fact]
    public async Task Upload_Persists_Schema_Metadata_And_Reads_Return_It_As_Alias()
    {
        var client = _factory.CreateClient();
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(new MemoryStream(SamplePdf.WithText("Invoice Number: INV-9\nTotal Amount: 42\nTax Amount: 2")));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "receipt.pdf");
        var upload = await client.PostAsync("/api/v1/documents/upload", content);
        var id = Guid.Parse(JsonDocument.Parse(await upload.Content.ReadAsStringAsync()).RootElement.GetProperty("documentId").GetString()!);

        var repo = _factory.Services.GetRequiredService<InMemoryDocumentRepository>();
        var stored = (await WaitForClassificationAsync(id))!;
        Assert.Equal("Invoice Processing", stored.SchemaName);
        Assert.Equal("1.0", stored.SchemaVersion);
        Assert.Equal("System", stored.SchemaSource);

        // Reads must return the stored value, not recompute it: change it and read again.
        stored.SchemaName = "Persisted Marker";
        await repo.UpsertAsync(stored);
        var list = await client.GetAsync("/api/v1/documents/repository?pageSize=100");
        var item = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .First(e => e.GetProperty("documentId").GetString() == id.ToString());
        Assert.Equal("Persisted Marker", item.GetProperty("schemaName").GetString());
        Assert.Equal("Persisted Marker", item.GetProperty("schema").GetString());
    }

    private async Task<DocumentContext?> WaitForClassificationAsync(Guid id)
    {
        var repo = _factory.Services.GetRequiredService<InMemoryDocumentRepository>();
        // Up to 60 seconds: reading the first PDF of a run loads the PDF library, which is slow on a busy machine.
        for (var i = 0; i < 600; i++)
        {
            var d = await repo.GetByIdAsync(id);
            if (d?.DocumentType is not null && d.SchemaName is not null) return d;
            await Task.Delay(100);
        }

        return await repo.GetByIdAsync(id);
    }
}
