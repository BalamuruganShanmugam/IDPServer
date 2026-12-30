using System.Net;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>What a customer's own user interface relies on: a total for the list, 404 for an unknown document, and no sample data.</summary>
public sealed class DocumentContractTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task The_Document_List_Sends_The_Number_Of_All_Matches_Not_Of_The_Page()
    {
        var marker = $"total-{Guid.NewGuid():N}";
        var documents = factory.Services.GetRequiredService<IDocumentRepository>();
        for (var i = 0; i < 3; i++)
        {
            await documents.UpsertAsync(new DocumentContext { TenantId = DefaultTenant.Id, OriginalFileName = $"{marker}-{i}.pdf", DisplayFileName = $"{marker}-{i}.pdf" });
        }

        var client = factory.CreateClient();

        var page = await client.GetAsync($"/api/v1/documents?search={marker}&page=2&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("3", page.Headers.GetValues("X-Total-Count").Single());
        using var body = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
        Assert.Equal(1, body.RootElement.GetProperty("data").GetArrayLength());
        Assert.False(body.RootElement.TryGetProperty("totalCount", out _));

        var none = await client.GetAsync($"/api/v1/documents?search={marker}-none&page=1&pageSize=2");
        Assert.Equal("0", none.Headers.GetValues("X-Total-Count").Single());
    }

    [Fact]
    public async Task A_Browser_On_Another_Address_May_Read_The_Total()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/documents?page=1&pageSize=1");
        request.Headers.Add("Origin", "http://localhost:5173");

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Contains("X-Total-Count", string.Join(',', response.Headers.GetValues("Access-Control-Expose-Headers")));
    }

    [Fact]
    public async Task An_Unknown_Document_Is_Not_Found()
    {
        var response = await factory.CreateClient().GetAsync($"/api/v1/documents/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(body.RootElement.GetProperty("succeeded").GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Invoice INV-1001")]
    public async Task Reading_The_Ocr_Text_Does_Not_Change_The_Document(string? savedText)
    {
        var documents = factory.Services.GetRequiredService<IDocumentRepository>();
        var document = new DocumentContext
        {
            TenantId = DefaultTenant.Id,
            OriginalFileName = "ocr.pdf",
            DisplayFileName = "ocr.pdf",
            DocumentType = "Invoice",
            ClassificationConfidence = 0.9m,
            SchemaName = "Invoice",
            SchemaVersion = "1.0.0"
        };
        document.TransitionTo(DocumentStatus.Processing);
        document.TransitionTo(DocumentStatus.ReviewRequired);
        document.CurrentStage = ProcessingStage.ExtractionCompleted;
        document.Progress = 100;
        document.OcrResult = savedText is null ? null : new OcrResult(document.Id, "test", savedText, 0.9m);
        await documents.UpsertAsync(document);
        var history = document.AuditTrail.Count;

        var response = await factory.CreateClient().GetAsync($"/api/v1/documents/{document.Id}/ocr");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(savedText is not null, body.RootElement.GetProperty("succeeded").GetBoolean());
        if (savedText is not null) Assert.Equal(savedText, body.RootElement.GetProperty("data").GetProperty("rawText").GetString());

        var after = await documents.GetByIdAsync(document.Id);
        Assert.Equal(DocumentStatus.ReviewRequired, after!.Status);
        Assert.Equal(ProcessingStage.ExtractionCompleted, after.CurrentStage);
        Assert.Equal(100, after.Progress);
        Assert.Equal(history, after.AuditTrail.Count);
    }

    [Theory]
    [InlineData("GET", "tenants/current")]
    [InlineData("GET", "tenants/dashboard")]
    [InlineData("GET", "tenants/demo")]
    [InlineData("GET", "processing/ocr")]
    [InlineData("GET", "processing/extraction")]
    [InlineData("GET", "processing/stages")]
    [InlineData("GET", "review/queue")]
    [InlineData("GET", "review/workbench")]
    [InlineData("POST", "review/approvals")]
    [InlineData("GET", "admin/summary")]
    [InlineData("GET", "admin/health")]
    public async Task The_Sample_Data_Addresses_Are_Gone(string method, string path)
    {
        var response = await factory.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/api/v1/{path}"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
