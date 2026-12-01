using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>
/// Reported flow: open the review (workspace read), lock it, validate a field and save the draft. Locking changes rowVersion, so a client that kept the
/// workspace's value got a 409 on its first save. The lock response now returns the current rowVersion, and a client that uses it saves cleanly.
/// </summary>
public sealed class ReviewLockRowVersionTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewLockRowVersionTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<(Review Review, Guid FieldId, Guid User)> SeedAsync()
    {
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "Contact", FieldValue = "(415) 555-0147", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        return (review, field.Id, Guid.NewGuid());
    }

    private async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> PostAsync(Guid id, string action, Guid user, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user.ToString());
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement, response.Headers.ETag?.Tag.Trim('"'));
    }

    private async Task<string> WorkspaceRowVersionAsync(Guid id) =>
        (await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace")).Headers.ETag!.Tag.Trim('"');

    [Fact]
    public async Task The_Lock_Response_Returns_The_Current_RowVersion_And_It_Matches_The_Workspace()
    {
        var (review, _, user) = await SeedAsync();
        var beforeLock = await WorkspaceRowVersionAsync(review.Id);

        var lockResult = await PostAsync(review.Id, "lock", user, null);

        Assert.Equal(HttpStatusCode.OK, lockResult.Status);
        var fromLock = lockResult.Body.GetProperty("rowVersion").GetString();
        Assert.Equal(await WorkspaceRowVersionAsync(review.Id), fromLock);
        Assert.Equal(fromLock, lockResult.ETag);
        Assert.NotEqual(beforeLock, fromLock);
    }

    [Fact]
    public async Task Open_Lock_Validate_Then_Save_Draft_Succeeds_When_The_Client_Uses_The_Lock_RowVersion()
    {
        var (review, fieldId, user) = await SeedAsync();
        _ = await WorkspaceRowVersionAsync(review.Id);
        var rowVersion = (await PostAsync(review.Id, "lock", user, null)).Body.GetProperty("rowVersion").GetString();

        var draft = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "(415) 555-0147 | Email: billing@techcore.com" } },
            rowVersion
        });

        Assert.Equal(HttpStatusCode.OK, draft.Status);
    }

    [Fact]
    public async Task A_RowVersion_Read_Before_Locking_Is_Still_Rejected_With_409()
    {
        var (review, fieldId, user) = await SeedAsync();
        var beforeLock = await WorkspaceRowVersionAsync(review.Id);
        await PostAsync(review.Id, "lock", user, null);

        var draft = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "changed" } },
            rowVersion = beforeLock
        });

        Assert.Equal(HttpStatusCode.Conflict, draft.Status);
    }

    [Fact]
    public async Task Each_Save_Returns_The_Next_RowVersion_So_Consecutive_Saves_Chain()
    {
        var (review, fieldId, user) = await SeedAsync();
        var rowVersion = (await PostAsync(review.Id, "lock", user, null)).Body.GetProperty("rowVersion").GetString();

        var first = await PostAsync(review.Id, "draft", user, new { modifiedFields = new[] { new { fieldId, action = "Validate" } }, rowVersion });
        var second = await PostAsync(review.Id, "draft", user, new { modifiedFields = new[] { new { fieldId, fieldValue = "second edit" } }, rowVersion = first.Body.GetProperty("rowVersion").GetString() });

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.NotEqual(first.Body.GetProperty("rowVersion").GetString(), second.Body.GetProperty("rowVersion").GetString());
    }

    [Fact]
    public async Task Renewing_The_Lock_Returns_The_New_RowVersion_Again()
    {
        var (review, _, user) = await SeedAsync();
        var first = (await PostAsync(review.Id, "lock", user, null)).Body.GetProperty("rowVersion").GetString();

        var renewed = (await PostAsync(review.Id, "lock", user, null)).Body.GetProperty("rowVersion").GetString();

        Assert.NotEqual(first, renewed);
        Assert.Equal(await WorkspaceRowVersionAsync(review.Id), renewed);
    }
}
