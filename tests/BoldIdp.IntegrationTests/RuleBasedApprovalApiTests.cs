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
/// FR-7D.7 over HTTP: approve re-checks the schema's rules; a failing error rule returns 422 ValidationRulesFailed with the issues;
/// overriding needs Review.Override and a reason and is audited; POST /validate checks unsaved values and saves nothing.
/// </summary>
public sealed class RuleBasedApprovalApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public RuleBasedApprovalApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    // The first enabled package gets a one-field schema and an error pattern rule on AccountNumber; the review is created against it with a failing value.
    private async Task<(Review Review, Guid FieldId)> SeedAsync()
    {
        var packages = _factory.Services.GetRequiredService<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository>();
        var record = (await packages.ListAsync()).First(r => r.Package.Enabled);
        var p = record.Package;
        var rule = new BoldIdp.Domain.SchemaPackages.ValidationRuleDefinition("acct", "Account", null, "AccountNumber",
            BoldIdp.Domain.SchemaPackages.ValidationRuleType.Pattern,
            new Dictionary<string, JsonElement> { ["pattern"] = JsonSerializer.SerializeToElement("^[0-9]{8,18}$") }, "Account number format is wrong");
        // A one-field schema, so the required-field gate and the package's own rules stay out of the way.
        var schema = new BoldIdp.Domain.SchemaPackages.SchemaDefinition(p.Schema.SchemaName, p.Schema.DocumentType,
            [new BoldIdp.Domain.SchemaPackages.FieldDefinition("AccountNumber", BoldIdp.Domain.SchemaPackages.FieldDataType.String, false, null, 1)]);
        await packages.ReplaceAsync(record, record with
        {
            Package = new BoldIdp.Domain.SchemaPackages.SchemaPackage(p.Metadata, p.DocumentType, p.SchemaName, schema,
            p.Classifier, p.Documentation, p.Mappings, p.Tests, [rule], p.TestAssetFiles, new BoldIdp.Domain.SchemaPackages.ReviewSettingsDefinition(true, true, true))
        });

        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "AccountNumber", FieldValue = "ABC", Confidence = 0.99m, ValidationStatus = "Validated" };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "rules.pdf", "Invoice", p.SchemaName, "1.0", new[] { ReviewReason.ValidationError }, new[] { field }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        // The export step finds the schema package through the document.
        await _factory.Services.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(new DocumentContext { Id = review.DocumentId, TenantId = Tenant, SchemaName = p.SchemaName });
        return (review, field.Id);
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> PostAsync(Guid id, string action, Guid user, object? body = null, string? permissions = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user.ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<string> RowVersionAsync(Guid id) =>
        (await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace")).Headers.ETag!.Tag.Trim('"');

    private async Task<BoldIdp.Domain.Exports.ExportJob?> ExportAsync(Review review, Guid user)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BoldIdp.Application.Exports.CreateExportJobHandler>()
            .HandleAsync(new ReviewCompleted(review.Id, Tenant, user, review.DocumentId, DateTime.UtcNow));
    }

    private static IEnumerable<string?> RuleIds(JsonElement body) => body.GetProperty("ruleIssues").EnumerateArray().Select(i => i.GetProperty("ruleId").GetString());

    [Fact]
    public async Task Approve_is_refused_with_422_and_the_failing_rules()
    {
        var (r, _) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);

        var (res, body) = await PostAsync(r.Id, "approve", user, new { rowVersion = await RowVersionAsync(r.Id) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal("ValidationRulesFailed", body.GetProperty("code").GetString());
        Assert.Contains("acct", RuleIds(body));
        Assert.All(body.GetProperty("ruleIssues").EnumerateArray(), i => Assert.Equal("error", i.GetProperty("severity").GetString()));
        Assert.NotEqual(BoldIdp.Domain.Reviews.ReviewStatus.Approved, (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!.ReviewStatus);
    }

    [Fact]
    public async Task Overriding_without_Review_Override_is_forbidden()
    {
        var (r, _) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user, permissions: "Review.Read,Review.Work");

        var (res, _) = await PostAsync(r.Id, "approve", user, new { rowVersion = await RowVersionAsync(r.Id), overrideReason = "Looks fine" }, "Review.Read,Review.Work");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.NotEqual(BoldIdp.Domain.Reviews.ReviewStatus.Approved, (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!.ReviewStatus);
    }

    [Fact]
    public async Task Overriding_with_Review_Override_and_a_reason_approves_and_is_audited()
    {
        var (r, _) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);

        var (res, body) = await PostAsync(r.Id, "approve", user, new { rowVersion = await RowVersionAsync(r.Id), overrideReason = "Bank confirmed the account by phone" });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Approved", body.GetProperty("reviewStatus").GetString());
        var history = await _factory.Services.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(Tenant, r.Id);
        var entry = Assert.Single(history, a => a.EventType == nameof(ReviewApprovalOverridden));
        Assert.Equal("Bank confirmed the account by phone", entry.Metadata["reason"]);
        Assert.Contains("acct@AccountNumber", entry.Metadata["ruleIssues"]);
        Assert.DoesNotContain(entry.Metadata.Values, v => v.Contains("ABC", StringComparison.Ordinal));

        // The override accepted the failure: "Block export when validation fails" no longer applies to this document.
        var workspace = JsonDocument.Parse(await (await _factory.CreateClient().GetAsync($"/api/v1/reviews/{r.Id}/workspace")).Content.ReadAsStringAsync()).RootElement;
        Assert.False(workspace.GetProperty("validation").GetProperty("exportBlocked").GetBoolean());
        Assert.NotEqual(BoldIdp.Application.Exports.ExportFailureReasons.ValidationFailed, (await ExportAsync(r, user))?.FailureReason);
    }

    [Fact]
    public async Task Export_is_blocked_while_an_error_rule_still_fails_without_an_override()
    {
        // An approval that never went through the rule gate (for example one made before the rule was added) still has an unresolved failure.
        var (seeded, _) = await SeedAsync();
        var user = Guid.NewGuid();
        var reviews = _factory.Services.GetRequiredService<IReviewRepository>();
        var review = (await reviews.GetAsync(Tenant, seeded.Id))!;
        review.AcquireLock(user, TimeSpan.FromMinutes(15), DateTime.UtcNow);
        review.Approve(user, null, null, Array.Empty<string>(), DateTime.UtcNow);
        await reviews.UpdateAsync(review);

        var job = await ExportAsync(review, user);

        Assert.NotNull(job);
        Assert.Equal(BoldIdp.Domain.Exports.ExportStatus.FailedPermanent, job!.Status);
        Assert.Equal(BoldIdp.Application.Exports.ExportFailureReasons.ValidationFailed, job.FailureReason);
    }

    [Fact]
    public async Task Validate_checks_unsaved_values_and_saves_nothing()
    {
        var (r, fieldId) = await SeedAsync();
        var user = Guid.NewGuid();
        await PostAsync(r.Id, "lock", user);
        var before = await RowVersionAsync(r.Id);

        var (failing, failingBody) = await PostAsync(r.Id, "validate", user, new { modifiedFields = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, failing.StatusCode);
        Assert.Contains(failingBody.GetProperty("issues").EnumerateArray(), i => i.GetProperty("ruleId").GetString() == "acct");

        var (fixedRes, fixedBody) = await PostAsync(r.Id, "validate", user, new { modifiedFields = new[] { new { fieldId, fieldValue = "12345678" } } });
        Assert.Equal(HttpStatusCode.OK, fixedRes.StatusCode);
        Assert.DoesNotContain(fixedBody.GetProperty("issues").EnumerateArray(), i => i.GetProperty("ruleId").GetString() == "acct");

        Assert.Equal(before, await RowVersionAsync(r.Id));
        Assert.Equal("ABC", (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, r.Id))!.GetEffectiveFields().Single().FieldValue);
    }
}
