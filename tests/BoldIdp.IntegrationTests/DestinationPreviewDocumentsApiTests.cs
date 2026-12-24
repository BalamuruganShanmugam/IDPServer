using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IDocumentRepository = BoldIdp.Domain.IDocumentRepository;

namespace BoldIdp.IntegrationTests;

/// <summary>Work item 0001: the preview of the destination wizard offers the approved documents, however they were approved.</summary>
public sealed class DestinationPreviewDocumentsApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Preview = "/api/v1/integrations/destinations/preview-documents";
    private readonly WebApplicationFactory<Program> _factory;

    public DestinationPreviewDocumentsApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task The_preview_offers_reviewed_and_auto_approved_documents()
    {
        var schema = $"S{Guid.NewGuid():N}";
        var reviewed = await SeedAsync(schema, "Extracted", review: true, approve: true);
        var auto = await SeedAsync(schema, "Automatic");
        var waiting = await SeedAsync(schema, "Not approved", review: true);
        // Many newer documents of another schema do not push this schema's documents out of the list.
        for (var i = 0; i < 25; i++) await SeedAsync("Other" + schema, "x");

        var listed = (await GetAsync(Preview)).EnumerateArray().Where(d => d.GetProperty("schemaName").GetString() == schema).Select(d => d.GetProperty("documentId").GetGuid()).ToList();

        Assert.Equal([auto, reviewed], listed);
        Assert.Equal("Approved", await NameAsync(reviewed));
        Assert.Equal("Automatic", await NameAsync(auto));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await SendAsync($"{Preview}/{waiting}")).StatusCode);
    }

    private async Task<Guid> SeedAsync(string schema, string value, bool review = false, bool approve = false)
    {
        var id = Guid.NewGuid();
        var document = new DocumentContext { Id = id, TenantId = DefaultTenant.Id, SchemaName = schema, SchemaVersion = "1.0", DocumentType = "Invoice", ClassificationConfidence = 0.95m, DisplayFileName = "a.pdf" };
        document.ExtractionResult = new ExtractionResult(id, "x", new Dictionary<string, string> { ["Name"] = value }, [new ExtractedField { Name = "Name", Value = value, Confidence = 0.95m, Source = "x" }], null);
        document.TransitionTo(DocumentStatus.Processing);
        if (!review || approve)
        {
            document.TransitionTo(DocumentStatus.Ready);
            document.TransitionTo(DocumentStatus.Completed);
        }

        if (!review) document.AddAudit(HistoryEventTypes.AutoApproved);
        await _factory.Services.GetRequiredService<IDocumentRepository>().UpsertAsync(document);
        if (!review) return id;

        var field = new DocumentExtractionField { FieldName = "Name", FieldValue = value, Confidence = 0.95m, ValidationStatus = "Validated" };
        var saved = Review.Create(DefaultTenant.Id, id, Guid.NewGuid(), "a.pdf", "Invoice", schema, "1.0", [ReviewReason.ManualReviewRequired], [field], DateTime.UtcNow);
        if (approve)
        {
            var user = Guid.NewGuid();
            saved.AcquireLock(user, TimeSpan.FromMinutes(15), DateTime.UtcNow);
            saved.Approve(user, [new FieldChange(field.Id, "Approved")], null, [], DateTime.UtcNow);
        }

        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(saved);
        return id;
    }

    private async Task<string?> NameAsync(Guid document) => (await GetAsync($"{Preview}/{document}")).GetProperty("fields").GetProperty("Name").GetString();

    private async Task<JsonElement> GetAsync(string url)
    {
        var body = JsonDocument.Parse(await (await SendAsync(url)).Content.ReadAsStringAsync()).RootElement;
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var data) ? data : body;
    }

    // As the web app calls it: no tenant header.
    private Task<HttpResponseMessage> SendAsync(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Permissions", "Integrations.Read");
        return _factory.CreateClient().SendAsync(request);
    }
}
