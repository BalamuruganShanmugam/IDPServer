using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.IntegrationTests;

/// <summary>POST /documents/{id}/review/approve approves the document's open review with every check of POST /reviews/{id}/approve.</summary>
public sealed class OlderApproveAddressTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Guid _user = Guid.NewGuid();

    public OlderApproveAddressTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private IReviewRepository Reviews => _factory.Services.GetRequiredService<IReviewRepository>();

    private BoldIdp.Domain.IDocumentRepository Documents => _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>();

    private async Task<Review> SeedAsync(string source)
    {
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "Vendor", FieldValue = "ACME", Confidence = 0.99m, ValidationStatus = "Validated", Source = source };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "older.pdf", "Memo", [ReviewReason.ManualReviewRequired], [field], DateTime.UtcNow);
        await Reviews.SaveAsync(review);
        await Documents.UpsertAsync(new DocumentContext { Id = review.DocumentId, TenantId = Tenant, FileName = "older.pdf", DocumentType = "Memo", ClassificationConfidence = 0.9m, SchemaName = "Memo", SchemaVersion = "1.0", Status = DocumentStatus.ReviewRequired });
        return review;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string url, object body, string? permissions = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", _user.ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> ApproveAsync(Guid documentId, object body, string? permissions = null) =>
        PostAsync($"/api/v1/documents/{documentId}/review/approve", body, permissions);

    private Task LockAsync(Review r) => PostAsync($"/api/v1/reviews/{r.Id}/lock", new { });

    private async Task<string> RowVersionAsync(Review r) =>
        (await _factory.CreateClient().GetAsync($"/api/v1/reviews/{r.Id}/workspace")).Headers.ETag!.Tag.Trim('"');

    [Theory]
    [InlineData("fields")]
    [InlineData("save")]
    [InlineData("reject")]
    public async Task Older_Write_Addresses_Are_Refused_While_Another_User_Holds_The_Lock(string action)
    {
        var review = await SeedAsync("Test");
        review.AcquireLock(Guid.NewGuid(), TimeSpan.FromMinutes(1), DateTime.UtcNow);
        await Reviews.UpdateAsync(review);

        object body = action switch
        {
            "fields" => new { fields = new[] { new { fieldName = "Vendor", currentValue = "OTHER" } } },
            "reject" => new { reason = "Duplicate Document" },
            _ => new { comments = "c" }
        };
        var (status, problem) = await PostAsync($"/api/v1/documents/{review.DocumentId}/review/{action}", body);

        Assert.Equal((HttpStatusCode)423, status);
        Assert.Equal("held-by-other", problem.GetProperty("reason").GetString());
        await AssertStillOpenAsync(review);
    }

    private async Task AssertStillOpenAsync(Review r)
    {
        Assert.NotEqual(ReviewStatus.Approved, (await Reviews.GetAsync(Tenant, r.Id))!.ReviewStatus);
        Assert.Equal(DocumentStatus.ReviewRequired, (await Documents.GetByIdAsync(r.DocumentId))!.Status);
    }

    [Fact]
    public async Task It_is_refused_while_an_ai_value_is_unconfirmed()
    {
        var r = await SeedAsync("AI");
        await LockAsync(r);

        var (status, body) = await ApproveAsync(r.DocumentId, new { comments = "ok", rowVersion = await RowVersionAsync(r) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("ReviewIncomplete", body.GetProperty("code").GetString());
        await AssertStillOpenAsync(r);
    }

    [Fact]
    public async Task It_needs_the_lock_and_the_current_row_version()
    {
        var r = await SeedAsync("SmartExtractor");
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(r.DocumentId, new { rowVersion = await RowVersionAsync(r) })).Status);

        await LockAsync(r);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(r.DocumentId, new { comments = "ok" })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(r.DocumentId, new { rowVersion = "AQ==" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(r.DocumentId, new { rowVersion = await RowVersionAsync(r) }, "Review.Read")).Status);
        await AssertStillOpenAsync(r);
    }

    [Fact]
    public async Task It_closes_the_review_and_completes_the_document()
    {
        var r = await SeedAsync("SmartExtractor");
        await LockAsync(r);

        var (status, _) = await ApproveAsync(r.DocumentId, new { comments = "looks right", rowVersion = await RowVersionAsync(r) });

        Assert.Equal(HttpStatusCode.OK, status);
        var stored = (await Reviews.GetAsync(Tenant, r.Id))!;
        Assert.Equal((ReviewStatus.Approved, _user, "looks right"), (stored.ReviewStatus, stored.ApprovedBy, stored.ApprovalComments));
        Assert.Equal(DocumentStatus.Completed, (await Documents.GetByIdAsync(r.DocumentId))!.Status);
        Assert.Contains(await _factory.Services.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(Tenant, r.Id), a => a.EventType == "ReviewApproved");
    }

    [Fact]
    public async Task A_document_without_an_open_review_cannot_be_approved()
    {
        var id = Guid.NewGuid();
        await Documents.UpsertAsync(new DocumentContext { Id = id, TenantId = Tenant, FileName = "none.pdf", DocumentType = "Memo", ClassificationConfidence = 0.9m, SchemaName = "Memo", SchemaVersion = "1.0", Status = DocumentStatus.ReviewRequired });

        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(id, new { rowVersion = "AQ==" })).Status);

        Assert.Equal(DocumentStatus.ReviewRequired, (await Documents.GetByIdAsync(id))!.Status);
    }
}
