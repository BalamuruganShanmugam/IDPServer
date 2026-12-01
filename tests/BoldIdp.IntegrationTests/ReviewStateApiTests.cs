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

/// <summary>IDP-RV-002/003/005 through the real HTTP API: explicit state persists, reload shows it, approval uses it.</summary>
public sealed class ReviewStateApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewStateApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private sealed record Seeded(Review Review, Guid InvoiceId, Guid VendorId, Guid User);

    private async Task<Seeded> SeedAsync()
    {
        var invoice = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "InvoiceNumber", FieldValue = "INV-1", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var vendor = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "VendorName", FieldValue = "ACME", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { invoice, vendor }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        var user = Guid.NewGuid();
        await PostAsync(review.Id, "lock", user, null);
        return new Seeded(review, invoice.Id, vendor.Id, user);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(Guid id, string action, Guid user, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user.ToString());
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<(string RowVersion, JsonElement Data)> WorkspaceAsync(Guid id)
    {
        var response = await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace");
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (response.Headers.ETag!.Tag.Trim('"'), root.TryGetProperty("data", out var d) ? d : root);
    }

    private static string State(JsonElement data, string name) =>
        data.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("fieldName").GetString() == name).GetProperty("reviewState").GetString()!;

    private static string Value(JsonElement data, string name) =>
        data.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("fieldName").GetString() == name).GetProperty("fieldValue").GetString()!;

    [Fact]
    public async Task Validate_Action_Without_A_Value_Persists_And_Survives_Reload()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var draft = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, action = "Validate" } }, rowVersion = rv });

        Assert.Equal(HttpStatusCode.OK, draft.Status);
        var (_, reloaded) = await WorkspaceAsync(s.Review.Id);
        Assert.Equal("Validated", State(reloaded, "InvoiceNumber"));
        Assert.Equal("INV-1", Value(reloaded, "InvoiceNumber"));
        Assert.Equal("NeedsReview", State(reloaded, "VendorName"));
    }

    [Fact]
    public async Task Workspace_Approval_Verdict_Tracks_Persisted_State_And_Matches_The_Approve_Call()
    {
        var s = await SeedAsync();
        var (rv, before) = await WorkspaceAsync(s.Review.Id);
        Assert.False(before.GetProperty("approval").GetProperty("canApprove").GetBoolean());
        Assert.Equal(2, before.GetProperty("approval").GetProperty("remainingCount").GetInt32());

        var blocked = await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.Status);

        await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new object[] { new { fieldId = s.InvoiceId, action = "Validate" }, new { fieldId = s.VendorId, action = "Validate" } }, rowVersion = rv });
        var (rv2, after) = await WorkspaceAsync(s.Review.Id);
        Assert.True(after.GetProperty("approval").GetProperty("canApprove").GetBoolean());
        Assert.Equal(0, after.GetProperty("approval").GetProperty("remainingCount").GetInt32());

        var approved = await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv2 });
        Assert.Equal(HttpStatusCode.OK, approved.Status);
    }

    [Fact]
    public async Task Empty_Location_Object_Is_Accepted_And_Not_Stored()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var draft = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, fieldValue = "INV-9", locationMetadata = new { } } }, rowVersion = rv });

        Assert.Equal(HttpStatusCode.OK, draft.Status);
        var (_, data) = await WorkspaceAsync(s.Review.Id);
        Assert.Equal("Corrected", State(data, "InvoiceNumber"));
        var field = data.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("fieldName").GetString() == "InvoiceNumber");
        Assert.Equal(JsonValueKind.Null, field.GetProperty("locationMetadata").ValueKind);
    }

    [Fact]
    public async Task Partly_Filled_Location_Returns_400_Naming_Only_The_Bad_Parts()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var draft = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, fieldValue = "x", locationMetadata = new { pageNumber = 1, x = 1, y = 1, width = 0, height = 5 } } }, rowVersion = rv });

        Assert.Equal(HttpStatusCode.BadRequest, draft.Status);
        var text = draft.Body.GetRawText();
        Assert.Contains("locationMetadata.width", text);
        Assert.DoesNotContain("locationMetadata.pageNumber", text);
    }

    [Fact]
    public async Task Unknown_ReviewAction_Property_Is_Still_Rejected_And_Correct_Without_A_Value_Is_Rejected()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var unknown = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, reviewAction = "Validate" } }, rowVersion = rv });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);

        var noValue = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, action = "Correct" } }, rowVersion = rv });
        Assert.Equal(HttpStatusCode.BadRequest, noValue.Status);
    }

    [Fact]
    public async Task Terminal_Review_Workspace_Has_No_Approval_Block()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);
        await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new object[] { new { fieldId = s.InvoiceId, action = "Validate" }, new { fieldId = s.VendorId, action = "Validate" } }, rowVersion = rv });
        var (rv2, _) = await WorkspaceAsync(s.Review.Id);
        await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv2 });

        var (_, data) = await WorkspaceAsync(s.Review.Id);

        Assert.True(!data.TryGetProperty("approval", out var a) || a.ValueKind == JsonValueKind.Null);
    }

    // ---------- RV-003: draft response, workspace and the approve 422 describe the same blockers ----------

    [Fact]
    public async Task Draft_Workspace_And_Approve_422_Agree_On_What_Blocks_Approval()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var draft = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, action = "Validate" } }, rowVersion = rv });
        Assert.Equal(HttpStatusCode.OK, draft.Status);
        var draftData = draft.Body.TryGetProperty("data", out var dd) ? dd : draft.Body;
        var fromDraft = draftData.GetProperty("approval");

        var (rv2, workspace) = await WorkspaceAsync(s.Review.Id);
        var fromWorkspace = workspace.GetProperty("approval");

        var blocked = await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv2 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.Status);

        static string[] Names(JsonElement blockers, string property) => blockers.EnumerateArray().Select(b => b.GetProperty(property).GetString()!).OrderBy(n => n).ToArray();

        Assert.False(fromDraft.GetProperty("canApprove").GetBoolean());
        Assert.Equal(fromWorkspace.GetProperty("remainingCount").GetInt32(), fromDraft.GetProperty("remainingCount").GetInt32());
        Assert.Equal(Names(fromWorkspace.GetProperty("blockers"), "fieldName"), Names(fromDraft.GetProperty("blockers"), "fieldName"));
        Assert.Equal(Names(fromWorkspace.GetProperty("blockers"), "fieldName"), Names(blocked.Body.GetProperty("blockers"), "fieldName"));
        Assert.Equal(Names(fromWorkspace.GetProperty("blockers"), "reason"), Names(blocked.Body.GetProperty("blockers"), "reason"));
        Assert.Equal("ReviewIncomplete", blocked.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Fixing_The_Last_Blocker_Flips_The_Draft_Verdict_And_Approval_Then_Succeeds()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);
        var first = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, action = "Validate" } }, rowVersion = rv });
        var (rv2, _) = await WorkspaceAsync(s.Review.Id);
        var second = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.VendorId, action = "Validate" } }, rowVersion = rv2 });

        var firstApproval = (first.Body.TryGetProperty("data", out var d1) ? d1 : first.Body).GetProperty("approval");
        var secondApproval = (second.Body.TryGetProperty("data", out var d2) ? d2 : second.Body).GetProperty("approval");
        Assert.False(firstApproval.GetProperty("canApprove").GetBoolean());
        Assert.True(secondApproval.GetProperty("canApprove").GetBoolean());
        Assert.Equal(0, secondApproval.GetProperty("remainingCount").GetInt32());

        var (rv3, _) = await WorkspaceAsync(s.Review.Id);
        var approved = await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv3 });
        Assert.Equal(HttpStatusCode.OK, approved.Status);
    }

    [Fact]
    public async Task Optional_Blockers_Are_Not_Described_As_Required_In_The_422()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var blocked = await PostAsync(s.Review.Id, "approve", s.User, new { rowVersion = rv });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.Status);
        var errors = blocked.Body.GetProperty("errors").EnumerateArray().ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.DoesNotContain("Required field", e.GetProperty("message").GetString()));
        Assert.All(blocked.Body.GetProperty("blockers").EnumerateArray(), b => Assert.False(b.GetProperty("required").GetBoolean()));
    }

    [Fact]
    public async Task Draft_Approval_Block_Is_Present_On_The_Wire_Alongside_The_Existing_Fields()
    {
        var s = await SeedAsync();
        var (rv, _) = await WorkspaceAsync(s.Review.Id);

        var draft = await PostAsync(s.Review.Id, "draft", s.User, new { modifiedFields = new[] { new { fieldId = s.InvoiceId, action = "Validate" } }, rowVersion = rv });

        var data = draft.Body.TryGetProperty("data", out var d) ? d : draft.Body;
        foreach (var existing in new[] { "reviewId", "reviewStatus", "summary", "savedAt", "rowVersion" })
        {
            Assert.True(data.TryGetProperty(existing, out _), $"existing property '{existing}' must still be returned");
        }

        Assert.True(data.TryGetProperty("approval", out var approval));
        Assert.True(approval.TryGetProperty("canApprove", out _));
        Assert.True(approval.TryGetProperty("remainingCount", out _));
        Assert.True(approval.TryGetProperty("blockers", out _));
    }
}
