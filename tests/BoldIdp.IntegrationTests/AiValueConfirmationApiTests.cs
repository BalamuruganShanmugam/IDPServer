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

/// <summary>Values filled in by AI over HTTP: marked, refused at approval while unconfirmed, and approved once a person decided on each.</summary>
public sealed class AiValueConfirmationApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Guid _user = Guid.NewGuid();

    public AiValueConfirmationApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(Guid id, string action, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", _user.ToString());
        var response = await _factory.CreateClient().SendAsync(request);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
    }

    private async Task<(string RowVersion, Dictionary<string, (bool FilledByAi, string State)> Fields, bool CanApprove)> WorkspaceAsync(Guid id)
    {
        var response = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace");
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (response.Headers.ETag!.Tag.Trim('"'),
            body.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("fieldName").GetString()!, f => (f.GetProperty("filledByAi").GetBoolean(), f.GetProperty("reviewState").GetString()!)),
            body.TryGetProperty("approval", out var a) && a.ValueKind == JsonValueKind.Object && a.GetProperty("canApprove").GetBoolean());
    }

    [Fact]
    public async Task Ai_values_are_marked_and_block_approval_until_each_is_confirmed_or_corrected()
    {
        DocumentExtractionField F(string name, string source) =>
            new() { Id = Guid.NewGuid(), FieldName = name, FieldValue = "v", Confidence = 0.99m, ValidationStatus = "Validated", Source = source };
        var confirmed = F("Vendor", "AI");
        var corrected = F("Number", "AI");
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "ai.pdf", "Memo", [ReviewReason.ManualReviewRequired], [confirmed, corrected, F("Total", "SmartExtractor")], DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        await PostAsync(review.Id, "lock", new { });

        var before = await WorkspaceAsync(review.Id);
        Assert.Equal((true, "NeedsReview"), before.Fields["Vendor"]);
        Assert.Equal((false, "AutoAccepted"), before.Fields["Total"]);
        Assert.False(before.CanApprove);
        var (refused, problem) = await PostAsync(review.Id, "approve", new { rowVersion = before.RowVersion });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.Equal("ReviewIncomplete", problem.GetProperty("code").GetString());

        var draft = await PostAsync(review.Id, "draft", new
        {
            rowVersion = before.RowVersion,
            modifiedFields = new object[] { new { fieldId = confirmed.Id, action = "Validate" }, new { fieldId = corrected.Id, fieldValue = "new", action = "Correct" } }
        });
        Assert.Equal(HttpStatusCode.OK, draft.Status);

        var after = await WorkspaceAsync(review.Id);
        Assert.Equal((true, "Validated"), after.Fields["Vendor"]);
        Assert.Equal((false, "Corrected"), after.Fields["Number"]);
        Assert.True(after.CanApprove);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(review.Id, "approve", new { rowVersion = after.RowVersion })).Status);
        Assert.True((await WorkspaceAsync(review.Id)).Fields["Vendor"].FilledByAi);
    }
}
