using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-004R-SERVER-REMEDIATION-01: ReviewRequired documents always have a Review record; queue, stats and backfill agree.</summary>
public sealed class ReviewRecordSyncTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewRecordSyncTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private DocumentContext NewReviewRequiredDocument(Guid tenant)
    {
        var doc = new DocumentContext(tenant, "claim.pdf", "application/pdf", 10, "Test", "ClaimDocument", "tester")
        {
            Status = DocumentStatus.ReviewRequired,
            CurrentStage = ProcessingStage.ExtractionCompleted,
            ClassificationResult = new ClassificationResult(Guid.Empty, "ClaimDocument", 90m, "m", "1", "Completed", new[] { "ClaimDocument" }),
            ExtractionResult = new ExtractionResult(Guid.Empty, "Smart", new Dictionary<string, string> { ["A"] = "1" },
                new[] { new ExtractedField { Name = "A", Value = "1", Confidence = 60m, PageNumber = 1, Source = "Smart" } }, null)
        };
        doc.DocumentType = "ClaimDocument";
        doc.ClassificationConfidence = 0.9m;
        doc.SchemaName = "Claim Processing";
        doc.SchemaVersion = "1.0";
        return doc;
    }

    private async Task<JsonElement> GetJsonAsync(string url, Guid? tenant)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        if (tenant.HasValue) { req.Headers.Add("X-Tenant-Id", tenant.Value.ToString()); }
        var res = await _factory.CreateClient().SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
    }

    private static readonly Guid Default = BoldIdp.Application.DefaultTenant.Id;


    [Fact]
    public async Task Deleted_Review_Is_Recreated_By_Backfill()
    {
        var docs = _factory.Services.GetRequiredService<InMemoryDocumentRepository>();
        var reviews = _factory.Services.GetRequiredService<IReviewRepository>();
        var doc = NewReviewRequiredDocument(Default);
        await docs.UpsertAsync(doc);
        using var scope = _factory.Services.CreateScope();
        var backfill = scope.ServiceProvider.GetRequiredService<ReviewBackfillService>();
        await backfill.RunAsync();
        var review = (await reviews.ListAsync(Default)).Single(r => r.DocumentId == doc.Id);

        await reviews.DeleteAsync(Default, review.Id);
        Assert.DoesNotContain(await reviews.ListAsync(Default), r => r.DocumentId == doc.Id);

        await backfill.RunAsync();
        Assert.Contains(await reviews.ListAsync(Default), r => r.DocumentId == doc.Id);
    }

    [Fact]
    public async Task EnsureReview_With_Empty_Tenant_Uses_Default_Tenant_Instead_Of_Skipping()
    {
        var doc = NewReviewRequiredDocument(Guid.Empty);
        var svc = _factory.Services.GetRequiredService<IReviewRecordService>();
        Assert.Equal(ReviewRecordOutcome.Created, await svc.EnsureReviewAsync(doc));
        Assert.Equal(Default, doc.TenantId);
        Assert.Equal(ReviewRecordOutcome.AlreadyExists, await svc.EnsureReviewAsync(doc));
        Assert.Single(await _factory.Services.GetRequiredService<IReviewRepository>().ListAsync(Default), r => r.DocumentId == doc.Id);
    }

    [Fact]
    public async Task EnsureReview_Without_Extraction_Is_Skipped()
    {
        var doc = NewReviewRequiredDocument(Default);
        doc.ExtractionResult = null;
        Assert.Equal(ReviewRecordOutcome.Skipped, await _factory.Services.GetRequiredService<IReviewRecordService>().EnsureReviewAsync(doc));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("8f2b1b2a-1fb5-4e1f-9c1f-7f1e5f4d2c01")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Upload_Ignores_Incoming_Tenant_And_Assigns_Default_Tenant(string? incomingTenant)
    {
        using var content = new MultipartFormDataContent();
        if (incomingTenant is not null)
        {
            content.Add(new StringContent(incomingTenant), "TenantId");
        }

        var file = new StreamContent(new MemoryStream("Invoice Number: INV-9\nTotal: 42"u8.ToArray()));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", "sample.pdf");
        var response = await _factory.CreateClient().PostAsync("/api/v1/documents/upload", content);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var id = Guid.Parse(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("documentId").GetString()!);
        var stored = await _factory.Services.GetRequiredService<InMemoryDocumentRepository>().GetByIdAsync(id);
        Assert.NotNull(stored);
        Assert.Equal(Default, stored!.TenantId);
    }
}
