using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Viewer flow for image documents: /file serves a converted PDF, the original stays downloadable, and highlights use the right unit.</summary>
public sealed class ViewerImageFlowTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ViewerImageFlowTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<DocumentContext> SeedAsync(string fileName, string contentType, byte[] bytes)
    {
        var doc = new DocumentContext(Tenant, fileName, contentType, bytes.Length, "Mock", "Invoice", "tester", fileName)
        {
            ContentBytes = bytes
        };
        await _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(doc);
        return doc;
    }

    [Fact]
    public async Task File_Endpoint_Serves_A_Converted_Pdf_For_A_Png_And_The_Original_On_Download()
    {
        var png = MockImages.Png(60, 40);
        var doc = await SeedAsync("scan.png", "image/png", png);
        var client = _factory.CreateClient();

        var view = await client.GetAsync($"/api/v1/documents/{doc.Id}/file");
        Assert.Equal(HttpStatusCode.OK, view.StatusCode);
        Assert.Equal("application/pdf", view.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await view.Content.ReadAsByteArrayAsync())[..4]));

        var download = await client.GetAsync($"/api/v1/documents/{doc.Id}/file?download=true");
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await download.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task File_Endpoint_Serves_Pdf_Documents_Exactly_As_Stored()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 not really");
        var doc = await SeedAsync("native.pdf", "application/pdf", bytes);

        var res = await _factory.CreateClient().GetAsync($"/api/v1/documents/{doc.Id}/file");

        Assert.Equal("application/pdf", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await res.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task File_Endpoint_Falls_Back_To_The_Original_When_The_Image_Cannot_Be_Converted()
    {
        var bytes = new byte[] { 1, 2, 3, 4, 5, 6 };
        var doc = await SeedAsync("broken.png", "image/png", bytes);

        var res = await _factory.CreateClient().GetAsync($"/api/v1/documents/{doc.Id}/file");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("image/png", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await res.Content.ReadAsByteArrayAsync());
    }

    private async Task<JsonElement> WorkspaceAsync(string contentType, string locationJson)
    {
        var doc = await SeedAsync("ws.img", contentType, MockImages.Png(10, 10));
        // The review workspace reads the pipeline document store, so the same document is registered there as an upload would.
        await _factory.Services.GetRequiredService<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository>().SaveAsync(new BoldIdp.Domain.Documents.Document
        {
            Id = doc.Id,
            FileName = "ws.img",
            ContentType = contentType,
            FileSize = 10
        });
        var field = new DocumentExtractionField
        {
            Id = Guid.NewGuid(),
            FieldName = "InvoiceNumber",
            FieldValue = "INV-1",
            Confidence = 0.5m,
            PageNumber = 1,
            Source = "SmartExtractor",
            ValidationStatus = "NeedsReview",
            LocationMetadata = locationJson
        };
        var review = Review.Create(Tenant, doc.Id, Guid.NewGuid(), "ws.img", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);

        var res = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{review.Id}/workspace");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        return body.TryGetProperty("data", out var d) ? d : body;
    }

    [Fact]
    public async Task Workspace_Normalizes_Image_Highlights_To_Page_Fractions()
    {
        var d = await WorkspaceAsync("image/png", "{\"pageNumber\":1,\"x\":200,\"y\":100,\"width\":400,\"height\":50,\"pageWidth\":2000,\"pageHeight\":1000}");

        var viewer = d.GetProperty("viewer");
        Assert.Equal("normalized", viewer.GetProperty("coordinateUnit").GetString());
        Assert.Equal("application/pdf", viewer.GetProperty("servedContentType").GetString());
        var loc = d.GetProperty("fields")[0].GetProperty("locationMetadata");
        Assert.Equal(0.1m, loc.GetProperty("x").GetDecimal());
        Assert.Equal(0.1m, loc.GetProperty("y").GetDecimal());
        Assert.Equal(0.2m, loc.GetProperty("width").GetDecimal());
        Assert.Equal(0.05m, loc.GetProperty("height").GetDecimal());
    }

    [Fact]
    public async Task Workspace_Keeps_Points_For_Pdf_And_For_Images_Without_Page_Size()
    {
        var pdf = await WorkspaceAsync("application/pdf", "{\"pageNumber\":1,\"x\":120.5,\"y\":88,\"width\":140,\"height\":18,\"pageWidth\":612,\"pageHeight\":792}");
        Assert.Equal("points", pdf.GetProperty("viewer").GetProperty("coordinateUnit").GetString());
        Assert.Equal(120.5m, pdf.GetProperty("fields")[0].GetProperty("locationMetadata").GetProperty("x").GetDecimal());

        var noSize = await WorkspaceAsync("image/png", "{\"pageNumber\":1,\"x\":120.5,\"y\":88,\"width\":140,\"height\":18}");
        Assert.Equal("points", noSize.GetProperty("viewer").GetProperty("coordinateUnit").GetString());
        Assert.Equal(120.5m, noSize.GetProperty("fields")[0].GetProperty("locationMetadata").GetProperty("x").GetDecimal());
    }
}
