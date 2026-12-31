using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Stored validation rules and review settings drive whether the pipeline opens a review, and mark the failing fields.</summary>
public sealed class ValidationReviewRoutingTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ValidationReviewRoutingTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<string> ConfigurePackageAsync(string? pattern, bool requireManualReview = false)
    {
        var repo = _factory.Services.GetRequiredService<ISchemaPackageRepository>();
        var record = (await repo.ListAsync()).First(r => r.Package.Enabled);
        var p = record.Package;
        var rules = pattern is null
            ? Array.Empty<ValidationRuleDefinition>()
            : [new ValidationRuleDefinition("acct-format", "Account format", null, "AccountNumber", ValidationRuleType.Pattern,
                new Dictionary<string, JsonElement> { ["pattern"] = JsonSerializer.SerializeToElement(pattern) }, "Account number format is wrong")];
        // One required field, which the test document has, so only the rule can ask for a review.
        var schema = new SchemaDefinition(p.SchemaName, p.DocumentType, [new BoldIdp.Domain.SchemaPackages.FieldDefinition("AccountNumber", FieldDataType.String, true, null, 1, "Account Number")]);
        var updated = new SchemaPackage(p.Metadata, p.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, rules, p.TestAssetFiles,
            new ReviewSettingsDefinition(RequireManualReview: requireManualReview));
        Assert.True(await repo.ReplaceAsync(record, record with { Package = updated }));
        return p.SchemaName;
    }

    private static DocumentContext Document(string schemaName, string accountNumber)
    {
        var doc = new DocumentContext(BoldIdp.Application.DefaultTenant.Id, "claim.pdf", "application/pdf", 10, "Test", "ClaimDocument", "tester")
        {
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.ExtractionCompleted,
            ClassificationResult = new ClassificationResult(Guid.Empty, "ClaimDocument", 95m, "m", "1", "Completed", new[] { "ClaimDocument" }),
            ExtractionResult = new ExtractionResult(Guid.Empty, "Smart", new Dictionary<string, string> { ["AccountNumber"] = accountNumber },
                new[] { new ExtractedField { Name = "Account Number", Value = accountNumber, Confidence = 98m, PageNumber = 1, Source = "Smart" } }, null)
        };
        doc.DocumentType = "ClaimDocument";
        doc.ClassificationConfidence = 0.95m;
        doc.SchemaName = schemaName;
        doc.SchemaVersion = "1.0";
        return doc;
    }

    private Task<ReviewRecordOutcome> EnsureAsync(DocumentContext doc) =>
        _factory.Services.GetRequiredService<IReviewRecordService>().EnsureReviewAsync(doc, false);

    [Fact]
    public async Task No_review_is_created_when_everything_passes()
    {
        var schema = await ConfigurePackageAsync("^[0-9]{8,18}$");
        var doc = Document(schema, "12345678");

        Assert.Equal(ReviewRecordOutcome.NotRequired, await EnsureAsync(doc));

        var reviews = await _factory.Services.GetRequiredService<IReviewRepository>().ListAsync(BoldIdp.Application.DefaultTenant.Id);
        Assert.DoesNotContain(reviews, r => r.DocumentId == doc.Id);
    }

    [Fact]
    public async Task Require_manual_review_forces_a_review_even_when_everything_passes()
    {
        var schema = await ConfigurePackageAsync("^[0-9]{8,18}$", requireManualReview: true);
        var doc = Document(schema, "12345678");

        Assert.Equal(ReviewRecordOutcome.Created, await EnsureAsync(doc));

        var reviews = await _factory.Services.GetRequiredService<IReviewRepository>().ListAsync(BoldIdp.Application.DefaultTenant.Id);
        Assert.Contains(ReviewReason.ManualReviewRequired, reviews.Single(r => r.DocumentId == doc.Id).Reasons);
    }

    [Fact]
    public async Task A_broken_rule_still_creates_a_review()
    {
        var schema = await ConfigurePackageAsync("^[0-9]{8,18}$");

        Assert.Equal(ReviewRecordOutcome.Created, await EnsureAsync(Document(schema, "ABC")));
    }
}
