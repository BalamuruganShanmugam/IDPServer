using System.Diagnostics;
using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewWorkspaceApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewWorkspaceApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static DocumentExtractionField Field(string name, string value, string status, string? loc = null) => new()
    {
        Id = Guid.NewGuid(), FieldName = name, FieldValue = value, Confidence = 0.5m, PageNumber = 1, Source = "SmartExtractor",
        ValidationStatus = status, LocationMetadata = loc
    };

    private async Task<Review> SeedAsync(IReadOnlyList<DocumentExtractionField> fields, Guid? tenant = null)
    {
        var review = Review.Create(tenant ?? Tenant, Guid.NewGuid(), Guid.NewGuid(), "ws.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, fields, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        return review;
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> GetAsync(Guid id, string? permissions = null, string? userId = null, string? tenantId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/reviews/{id}/workspace");
        if (userId is not null) request.Headers.Add("X-User-Id", userId);
        if (tenantId is not null) request.Headers.Add("X-Tenant-Id", tenantId);
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        var response = await _factory.CreateClient().SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static JsonElement Data(JsonElement b) => b.TryGetProperty("data", out var d) ? d : b;

    [Fact]
    public async Task Workspace_returns_contract_shape_and_etag()
    {
        var review = await SeedAsync(new[]
        {
            Field("InvoiceNumber", "INV-1", "NeedsReview", "{\"pageNumber\":1,\"x\":120.5,\"y\":88,\"width\":140,\"height\":18}"),
            Field("Vendor", "", "Missing")
        });
        var (response, body) = await GetAsync(review.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var d = Data(body);
        Assert.Equal(new[] { "review", "summary", "viewer", "fields", "validation", "approval" }, d.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("NeedsReview", d.GetProperty("review").GetProperty("reviewStatus").GetString());
        Assert.Equal(2, d.GetProperty("summary").GetProperty("totalFields").GetInt32());
        Assert.Equal(2, d.GetProperty("summary").GetProperty("issueCount").GetInt32());
        Assert.Equal($"/api/v1/documents/{review.DocumentId}/content", d.GetProperty("viewer").GetProperty("documentUrl").GetString());
        Assert.Equal("points", d.GetProperty("viewer").GetProperty("coordinateUnit").GetString());
        var fields = d.GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(120.5m, fields[0].GetProperty("locationMetadata").GetProperty("x").GetDecimal());
        Assert.Equal(JsonValueKind.Null, fields[1].GetProperty("locationMetadata").ValueKind);
        Assert.Equal(JsonValueKind.Null, fields[1].GetProperty("fieldValue").ValueKind);
        var rowVersion = d.GetProperty("review").GetProperty("rowVersion").GetString();
        Assert.Equal($"\"{rowVersion}\"", response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Resumed_review_shows_draft_overlay_and_lock_ownership()
    {
        var f = Field("A", "old", "NeedsReview");
        var review = await SeedAsync(new[] { f });
        var user = Guid.NewGuid();
        var now = DateTime.UtcNow;
        review.Start(user, now);
        review.AcquireLock(user, TimeSpan.FromMinutes(15), now);
        review.SaveDraft(user, new[] { new FieldChange(f.Id, "new") }, "n", TimeSpan.FromMinutes(15), now);
        await _factory.Services.GetRequiredService<IReviewRepository>().UpdateAsync(review);

        var (_, mine) = await GetAsync(review.Id, userId: user.ToString());
        var field = Data(mine).GetProperty("fields")[0];
        Assert.Equal("new", field.GetProperty("fieldValue").GetString());
        Assert.Equal("Modified", field.GetProperty("validationStatus").GetString());
        Assert.Equal("Reviewer", field.GetProperty("source").GetString());
        Assert.True(Data(mine).GetProperty("review").GetProperty("lock").GetProperty("isOwnedByCaller").GetBoolean());
        Assert.Equal(1, Data(mine).GetProperty("summary").GetProperty("modifiedFields").GetInt32());

        var (_, theirs) = await GetAsync(review.Id, userId: Guid.NewGuid().ToString());
        Assert.False(Data(theirs).GetProperty("review").GetProperty("lock").GetProperty("isOwnedByCaller").GetBoolean());
    }

    [Fact(Skip = "Cross-tenant isolation is out of scope until SDK-015 Multi-Tenant Framework (ST-001 single-tenant mode).")]
    public async Task Other_tenant_gets_404_problem_json()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated") });
        var (response, _) = await GetAsync(review.Id, tenantId: Other.ToString());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Without_Review_Read_is_403()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated") });
        var (response, _) = await GetAsync(review.Id, "Review.Work");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(25)]
    public async Task Workspace_works_with_zero_one_and_many_fields(int count)
    {
        var fields = Enumerable.Range(0, count).Select(i => Field("F" + i, "v", "Validated")).ToList();
        var review = await SeedAsync(fields);
        var (response, body) = await GetAsync(review.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var d = Data(body);
        Assert.Equal(count, d.GetProperty("fields").GetArrayLength());
        Assert.Equal(count, d.GetProperty("summary").GetProperty("totalFields").GetInt32());
        Assert.Equal(0, d.GetProperty("summary").GetProperty("issueCount").GetInt32());
        Assert.Equal(count == 0 ? 0m : 50m, d.GetProperty("summary").GetProperty("overallConfidence").GetDecimal());
        Assert.Equal(count, d.GetProperty("summary").GetProperty("lowConfidenceFields").GetInt32());
        Assert.Equal(1, d.GetProperty("viewer").GetProperty("pageCount").GetInt32());
    }

    [Fact]
    public async Task Fields_expose_confidence_on_a_0_to_100_scale_and_isModified()
    {
        var modified = Field("Changed", "v", "Modified");
        modified.Confidence = 0.92m;
        var review = await SeedAsync(new[] { modified, Field("Same", "v", "Validated") });
        var (_, body) = await GetAsync(review.Id);
        var fields = Data(body).GetProperty("fields").EnumerateArray().ToList();
        var changed = fields.Single(f => f.GetProperty("fieldName").GetString() == "Changed");
        var same = fields.Single(f => f.GetProperty("fieldName").GetString() == "Same");
        Assert.Equal(92m, changed.GetProperty("confidence").GetDecimal());
        Assert.True(changed.GetProperty("isModified").GetBoolean());
        Assert.False(same.GetProperty("isModified").GetBoolean());
        Assert.Equal(1, Data(body).GetProperty("summary").GetProperty("modifiedFields").GetInt32());
    }

    [Fact]
    public async Task Viewer_exposes_viewerDocumentUrl_and_isConvertedToPdf()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated") });
        var (_, body) = await GetAsync(review.Id);
        var viewer = Data(body).GetProperty("viewer");
        Assert.EndsWith("/content", viewer.GetProperty("viewerDocumentUrl").GetString());
        Assert.False(viewer.GetProperty("isConvertedToPdf").GetBoolean());
    }

    [Fact]
    public async Task Open_review_has_no_approval_or_rejection_block()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated") });
        var (_, body) = await GetAsync(review.Id);
        var r = Data(body).GetProperty("review");
        Assert.True(r.GetProperty("approval").ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.True(r.GetProperty("rejection").ValueKind == System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Workspace_reports_validation_issues_from_the_schema_package_rules()
    {
        var packages = _factory.Services.GetRequiredService<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository>();
        var record = (await packages.ListAsync()).First(r => r.Package.Enabled);
        var p = record.Package;
        var rule = new BoldIdp.Domain.SchemaPackages.ValidationRuleDefinition("acct", "Account", null, "AccountNumber",
            BoldIdp.Domain.SchemaPackages.ValidationRuleType.Pattern,
            new Dictionary<string, JsonElement> { ["pattern"] = JsonSerializer.SerializeToElement("^[0-9]{8,18}$") }, "Account number format is wrong");
        await packages.ReplaceAsync(record, record with { Package = new BoldIdp.Domain.SchemaPackages.SchemaPackage(p.Metadata, p.DocumentType, p.SchemaName, p.Schema,
            p.Classifier, p.Documentation, p.Mappings, p.Tests, [rule], p.TestAssetFiles, new BoldIdp.Domain.SchemaPackages.ReviewSettingsDefinition(true, true, true)) });

        var bad = Field("AccountNumber", "ABC", "NeedsReview");
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "ws.pdf", "Invoice", p.SchemaName, "1.0", new[] { ReviewReason.ValidationError }, new[] { bad }, DateTime.UtcNow);
        await _factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);

        var validation = Data((await GetAsync(review.Id)).Body).GetProperty("validation");
        Assert.True(validation.GetProperty("highlightFailedFields").GetBoolean());
        Assert.True(validation.GetProperty("requireManualReview").GetBoolean());
        Assert.True(validation.GetProperty("blockExportOnValidationFailure").GetBoolean());
        Assert.True(validation.GetProperty("exportBlocked").GetBoolean());
        // FR-7D.7: the package's own schema expression rules (here "statement-period-required") are reported too, so find this rule's issue by id.
        var issues = validation.GetProperty("issues").EnumerateArray().ToList();
        // Rules that could not run (a field they read is missing) are listed but not counted.
        var evaluated = issues.Count(i => !i.TryGetProperty("evaluation", out var e) || e.GetString() != "notEvaluated");
        Assert.Equal(evaluated, validation.GetProperty("issueCount").GetInt32());
        var issue = Assert.Single(issues, i => i.GetProperty("ruleId").GetString() == "acct");
        Assert.Equal("AccountNumber", issue.GetProperty("fieldName").GetString());
        Assert.Equal("pattern", issue.GetProperty("code").GetString());
        Assert.Equal("error", issue.GetProperty("severity").GetString());
        Assert.Equal("Account number format is wrong", issue.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Empty_workspace_serializes_fields_as_empty_array_and_summary_zeros()
    {
        var review = await SeedAsync(Array.Empty<DocumentExtractionField>());
        var (_, body) = await GetAsync(review.Id);
        var d = Data(body);
        Assert.Equal(JsonValueKind.Array, d.GetProperty("fields").ValueKind);
        foreach (var name in new[] { "totalFields", "validatedFields", "needsReviewFields", "missingFields", "modifiedFields", "issueCount" })
        {
            Assert.Equal(0, d.GetProperty("summary").GetProperty(name).GetInt32());
        }
    }

    [Fact]
    public async Task Validator_is_registered_once_and_runs_in_the_mediator_pipeline()
    {
        using var scope = _factory.Services.CreateScope();
        var validators = scope.ServiceProvider.GetServices<FluentValidation.IValidator<BoldIdp.Application.Reviews.Workspace.GetReviewWorkspaceQuery>>().ToList();
        Assert.Single(validators);
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.IMediator>();
        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            mediator.Send(new BoldIdp.Application.Reviews.Workspace.GetReviewWorkspaceQuery(Tenant, null, Guid.Empty)));
        Assert.Single(ex.Errors);
    }

    [Fact]
    public async Task Empty_guid_review_id_is_rejected_by_validator_over_http()
    {
        var (response, body) = await GetAsync(Guid.Empty);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("reviewId", body.GetProperty("errors")[0].GetProperty("field").GetString());
    }

    [Fact]
    public async Task Expired_lock_is_omitted_and_foreign_lock_is_not_owned()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "NeedsReview") });
        var owner = Guid.NewGuid();
        var past = DateTime.UtcNow.AddHours(-1);
        review.Start(owner, past);
        review.AcquireLock(owner, TimeSpan.FromMinutes(1), past);
        await _factory.Services.GetRequiredService<IReviewRepository>().UpdateAsync(review);
        var (_, body) = await GetAsync(review.Id, userId: owner.ToString());
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("review").GetProperty("lock").ValueKind);
    }

    [Fact]
    public async Task Approved_review_returns_approved_data()
    {
        var f = Field("A", "old", "NeedsReview");
        var review = await SeedAsync(new[] { f });
        var user = Guid.NewGuid();
        var now = DateTime.UtcNow;
        review.Start(user, now);
        review.AcquireLock(user, TimeSpan.FromMinutes(15), now);
        review.SaveDraft(user, new[] { new FieldChange(f.Id, "final") }, null, TimeSpan.FromMinutes(15), now);
        review.Approve(user, null, null, Array.Empty<string>(), now);
        await _factory.Services.GetRequiredService<IReviewRepository>().UpdateAsync(review);
        var (response, body) = await GetAsync(review.Id, userId: user.ToString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Approved", Data(body).GetProperty("review").GetProperty("reviewStatus").GetString());
        Assert.Equal("final", Data(body).GetProperty("fields")[0].GetProperty("fieldValue").GetString());
    }

    [Fact]
    public async Task Missing_document_gives_null_content_type()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated") });
        var (_, body) = await GetAsync(review.Id);
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("viewer").GetProperty("contentType").ValueKind);
    }

    [Fact]
    public async Task Malformed_location_metadata_becomes_null()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "Validated", "not-json") });
        var (response, body) = await GetAsync(review.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("fields")[0].GetProperty("locationMetadata").ValueKind);
    }

    [Fact]
    public async Task Workspace_is_read_only()
    {
        var review = await SeedAsync(new[] { Field("A", "v", "NeedsReview") });
        var before = review.RowVersion.ToArray();
        var (response, _) = await GetAsync(review.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, review.Id))!;
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview, after.ReviewStatus);
        Assert.Null(after.Lock);
        Assert.Null(after.AssignedTo);
        Assert.Equal(before, after.RowVersion);
    }

    [Fact]
    public async Task Workspace_with_500_fields_loads_within_one_second()
    {
        var fields = Enumerable.Range(0, 500).Select(i => Field("F" + i, "v" + i, i % 2 == 0 ? "Validated" : "NeedsReview")).ToList();
        var review = await SeedAsync(fields);
        await GetAsync(review.Id); // warm up
        var sw = Stopwatch.StartNew();
        var (response, body) = await GetAsync(review.Id);
        sw.Stop();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(500, Data(body).GetProperty("fields").GetArrayLength());
        Assert.True(sw.ElapsedMilliseconds <= 1000, $"took {sw.ElapsedMilliseconds} ms");
    }
}
