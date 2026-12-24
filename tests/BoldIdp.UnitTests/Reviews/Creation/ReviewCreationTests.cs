using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Creation;

public sealed class ReviewCreationTests
{
    private static readonly Guid Tenant = ReviewTestSupport.Tenant;

    private sealed class FakeSchemas : IExtractionSchemaService
    {
        public ExtractionSchema? Schema { get; set; }

        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken cancellationToken) => Task.FromResult(Schema);
    }

    private sealed class FakeConfig : ITenantReviewConfigurationProvider
    {
        public ReviewThresholds Thresholds { get; set; } = new();

        public Task<ReviewThresholds> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Thresholds);
    }

    private static ExtractedFieldDto F(string name, string value, double confidence, string status = "Validated") =>
        new() { FieldId = Guid.NewGuid(), FieldName = name, FieldValue = value, Confidence = confidence, PageNumber = 1, ValidationStatus = status };

    private static ExtractionCompletedEvent Event(
        IReadOnlyCollection<ExtractedFieldDto>? fields = null,
        decimal classification = 0.95m,
        IReadOnlyCollection<ValidationErrorDto>? errors = null,
        bool manual = false,
        Guid? extractionId = null) =>
        new(Tenant, Guid.NewGuid(), extractionId ?? Guid.NewGuid(), "Invoice", null, null, classification,
            fields ?? new[] { F("InvoiceNumber", "INV-1", 0.99), F("VendorName", "ACME", 0.99) },
            errors ?? Array.Empty<ValidationErrorDto>(), manual, DateTime.UtcNow);

    private static ExtractionSchema Schema(params (string Name, bool Required, decimal Threshold)[] fields) => new()
    {
        DocumentType = "Invoice",
        Fields = fields.Select(f => new FieldDefinition { Name = f.Name, Required = f.Required, ConfidenceThreshold = f.Threshold }).ToList()
    };

    private static ReviewCreationEvaluation Eval(ExtractionCompletedEvent e, ExtractionSchema? schema = null, ReviewThresholds? t = null) =>
        ReviewReasonEvaluator.Evaluate(e, schema, t ?? new ReviewThresholds());

    // ---- T-04.1.0 contracts
    [Fact]
    public void Threshold_defaults_match_spec()
    {
        var t = new ReviewThresholds();
        Assert.Equal(0.80m, t.ClassificationThreshold);
        Assert.Equal(0.85m, t.OverallConfidenceThreshold);
        Assert.Equal(0.85m, t.FieldConfidenceThreshold);
    }

    // ---- T-04.2.2 no reason -> no review
    [Fact]
    public void Clean_extraction_requires_no_review()
    {
        var result = Eval(Event(), Schema(("InvoiceNumber", true, 0m)));
        Assert.False(result.RequiresReview);
        Assert.Empty(result.Reasons);
    }

    [Fact]
    public void Manual_flag_false_adds_nothing()
    {
        Assert.False(Eval(Event(manual: false)).RequiresReview);
    }

    // ---- T-04.2.1 individual triggers
    [Fact]
    public void Classification_below_threshold_is_uncertain()
    {
        Assert.Equal(new[] { ReviewReason.ClassificationUncertain }, Eval(Event(classification: 0.79m)).Reasons);
        Assert.Equal(new[] { ReviewReason.ClassificationUncertain }, Eval(Event(classification: 0.95m) with { SchemaUncertain = true }).Reasons);
    }

    [Fact]
    public void Classification_at_threshold_is_not_uncertain()
    {
        Assert.False(Eval(Event(classification: 0.80m)).RequiresReview);
    }

    [Fact]
    public void Tenant_threshold_changes_outcome()
    {
        var e = Event(classification: 0.85m);
        Assert.False(Eval(e).RequiresReview);
        Assert.True(Eval(e, null, new ReviewThresholds { ClassificationThreshold = 0.9m }).RequiresReview);
    }

    [Fact]
    public void Validation_errors_add_validation_reason()
    {
        var e = Event(errors: new[] { new ValidationErrorDto("InvoiceNumber", "bad", "Format") });
        Assert.Equal(new[] { ReviewReason.ValidationError }, Eval(e).Reasons);
    }

    [Fact]
    public void Low_field_confidence_adds_low_confidence()
    {
        var e = Event(new[] { F("A", "x", 0.99), F("B", "y", 0.70) });
        Assert.Contains(ReviewReason.LowConfidence, Eval(e).Reasons);
    }

    [Fact]
    public void Schema_field_threshold_overrides_tenant_threshold()
    {
        var e = Event(new[] { F("A", "x", 0.95), F("B", "y", 0.95) });
        Assert.DoesNotContain(ReviewReason.LowConfidence, Eval(e, Schema(("A", false, 0.90m))).Reasons);
        Assert.Contains(ReviewReason.LowConfidence, Eval(e, Schema(("A", false, 0.99m))).Reasons);
    }

    [Fact]
    public void Low_overall_confidence_adds_low_confidence()
    {
        var e = Event(new[] { F("A", "x", 0.83), F("B", "y", 0.83) });
        Assert.Contains(ReviewReason.LowConfidence, Eval(e, null, new ReviewThresholds { FieldConfidenceThreshold = 0.5m }).Reasons);
    }

    [Fact]
    public void Manual_flag_true_alone_is_sole_manual_reason_and_primary()
    {
        var evaluation = Eval(Event(manual: true));
        Assert.Equal(new[] { ReviewReason.ManualReviewRequired }, evaluation.Reasons);
    }

    // ---- precedence matrix (applied by Review.Create)
    [Fact]
    public void All_reasons_follow_precedence_and_manual_is_never_primary_with_others()
    {
        var e = Event(
            new[] { F("InvoiceNumber", "", 0, "Missing"), F("B", "y", 0.5) },
            classification: 0.1m,
            errors: new[] { new ValidationErrorDto("B", "bad", "Format") },
            manual: true);
        var evaluation = Eval(e, Schema(("InvoiceNumber", true, 0m)));
        var review = Review.Create(Tenant, e.DocumentId, e.ExtractionId, "d", "Invoice", evaluation.Reasons, evaluation.Fields, DateTime.UtcNow);
        Assert.Equal(ReviewReason.ClassificationUncertain, review.ReviewReason);
        Assert.Equal(
            new[] { ReviewReason.ClassificationUncertain, ReviewReason.MissingRequiredField, ReviewReason.ValidationError, ReviewReason.LowConfidence, ReviewReason.ManualReviewRequired },
            review.Reasons);
    }

    [Theory]
    [InlineData(ReviewReason.MissingRequiredField, ReviewReason.ValidationError)]
    [InlineData(ReviewReason.ValidationError, ReviewReason.LowConfidence)]
    [InlineData(ReviewReason.LowConfidence, ReviewReason.ManualReviewRequired)]
    public void Primary_is_highest_precedence_pair(ReviewReason higher, ReviewReason lower)
    {
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "Invoice", new[] { lower, higher },
            new[] { ReviewTestSupport.Field("A", "x", 0.9m, FieldValidationStatus.Validated) }, DateTime.UtcNow);
        Assert.Equal(higher, review.ReviewReason);
    }

    // ---- T-04.3 required fields
    [Theory]
    [InlineData("")]
    public void Empty_required_field_becomes_missing(string value)
    {
        var e = Event(new[] { F("InvoiceNumber", value, 0.9) });
        var evaluation = Eval(e, Schema(("InvoiceNumber", true, 0m)));
        Assert.Contains(ReviewReason.MissingRequiredField, evaluation.Reasons);
        Assert.Equal("Missing", evaluation.Fields.Single().ValidationStatus);
    }

    [Fact]
    public void Absent_required_field_is_added_as_missing()
    {
        var evaluation = Eval(Event(), Schema(("PoNumber", true, 0m)));
        var added = evaluation.Fields.Single(f => f.FieldName == "PoNumber");
        Assert.Equal("Missing", added.ValidationStatus);
        Assert.Contains(ReviewReason.MissingRequiredField, evaluation.Reasons);
    }

    [Fact]
    public void Required_field_with_Missing_status_is_unresolved()
    {
        var e = Event(new[] { F("InvoiceNumber", "INV", 0.9, "Missing") });
        Assert.Contains(ReviewReason.MissingRequiredField, Eval(e, Schema(("InvoiceNumber", true, 0m))).Reasons);
    }

    [Fact]
    public void Optional_missing_field_is_ignored_for_reason()
    {
        var e = Event(new[] { F("InvoiceNumber", "INV", 0.99), F("DueDate", "", 0, "Missing") });
        var result = Eval(e, Schema(("InvoiceNumber", true, 0m), ("DueDate", false, 0m)));
        Assert.DoesNotContain(ReviewReason.MissingRequiredField, result.Reasons);
    }

    [Fact]
    public void Null_schema_means_no_required_fields()
    {
        Assert.False(Eval(Event(new[] { F("A", "", 0.9, "Validated") }), null).RequiresReview);
    }

    [Fact]
    public void Missing_required_field_counts_toward_issue_count()
    {
        var e = Event(new[] { F("InvoiceNumber", "", 0, "Missing") });
        var evaluation = Eval(e, Schema(("InvoiceNumber", true, 0m)));
        var review = Review.Create(Tenant, e.DocumentId, e.ExtractionId, "d", "Invoice", evaluation.Reasons, evaluation.Fields, DateTime.UtcNow);
        Assert.Equal(1, review.IssueCount);
    }

    // ---- handler / guard / event
    private static (IMediator Mediator, InMemoryReviewRepository Reviews, FakeSchemas Schemas, FakeConfig Config) Build()
    {
        var reviews = new InMemoryReviewRepository();
        var schemas = new FakeSchemas();
        var config = new FakeConfig();
        var services = new ServiceCollection();
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewRepository>(reviews);
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository>(new InMemoryDocumentRepository());
        services.AddSingleton<IExtractionSchemaService>(schemas);
        services.AddSingleton<ITenantReviewConfigurationProvider>(config);
        services.AddMediatR(typeof(BoldIdp.Application.AssemblyReference).Assembly);
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IMediator>(), reviews, schemas, config);
    }

    [Fact]
    public async Task Event_creates_review_in_needs_review_with_snapshot_and_event()
    {
        var (mediator, reviews, _, _) = Build();
        var e = Event(classification: 0.5m);
        await mediator.Publish(new ExtractionCompletedNotification(e));

        var list = await reviews.ListAsync(Tenant);
        var review = Assert.Single(list);
        Assert.Equal(ReviewStatus.NeedsReview, review.ReviewStatus);
        Assert.Equal(e.ExtractionId, review.ExtractionId);
        Assert.Equal(e.Fields.Count, review.OriginalFields.Count);
        Assert.Contains(review.DomainEvents, x => x is ReviewCreated);
    }

    [Fact]
    public async Task Event_without_reason_creates_nothing()
    {
        var (mediator, reviews, _, _) = Build();
        await mediator.Publish(new ExtractionCompletedNotification(Event()));
        Assert.Empty(await reviews.ListAsync(Tenant));
    }

    [Fact]
    public async Task Duplicate_event_is_a_noop()
    {
        var (mediator, reviews, _, _) = Build();
        var e = Event(classification: 0.5m);
        var first = await mediator.Send(new CreateReviewCommand(e));
        var second = await mediator.Send(new CreateReviewCommand(e));
        Assert.Equal(CreateReviewOutcome.Created, first.Outcome);
        Assert.Equal(CreateReviewOutcome.DuplicateActiveReview, second.Outcome);
        Assert.Single(await reviews.ListAsync(Tenant));
    }

    [Fact]
    public async Task Concurrent_duplicate_events_create_one_review()
    {
        var (mediator, reviews, _, _) = Build();
        var e = Event(classification: 0.5m);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => mediator.Send(new CreateReviewCommand(e))));
        Assert.Single(await reviews.ListAsync(Tenant));
    }

    [Fact]
    public async Task Re_extraction_after_rejection_creates_new_review()
    {
        var (mediator, reviews, _, _) = Build();
        var e = Event(classification: 0.5m);
        var created = await mediator.Send(new CreateReviewCommand(e));
        var review = (await reviews.GetAsync(Tenant, created.ReviewId!.Value))!;
        review.AcquireLock(ReviewTestSupport.UserA, ReviewTestSupport.LockDuration, DateTime.UtcNow);
        review.Reject(ReviewTestSupport.UserA, "Bad scan", "notes", DateTime.UtcNow);
        await reviews.UpdateAsync(review);

        var again = await mediator.Send(new CreateReviewCommand(e));
        Assert.Equal(CreateReviewOutcome.Created, again.Outcome);
        Assert.Equal(2, (await reviews.ListAsync(Tenant)).Count);
    }

    [Fact]
    public async Task Active_review_in_other_tenant_does_not_block()
    {
        var (mediator, reviews, _, _) = Build();
        var e = Event(classification: 0.5m);
        await mediator.Send(new CreateReviewCommand(e));
        var other = e with { TenantId = Guid.NewGuid() };
        Assert.Equal(CreateReviewOutcome.Created, (await mediator.Send(new CreateReviewCommand(other))).Outcome);
        Assert.Single(await reviews.ListAsync(Tenant));
    }

    [Fact]
    public async Task Handler_uses_schema_and_thresholds_from_providers()
    {
        var (mediator, reviews, schemas, config) = Build();
        schemas.Schema = Schema(("InvoiceNumber", true, 0m));
        config.Thresholds = new ReviewThresholds { ClassificationThreshold = 0.99m };
        var e = Event(new[] { F("InvoiceNumber", "", 0, "Missing") }, classification: 0.95m);
        var result = await mediator.Send(new CreateReviewCommand(e));
        var review = (await reviews.GetAsync(Tenant, result.ReviewId!.Value))!;
        Assert.Equal(ReviewReason.ClassificationUncertain, review.ReviewReason);
        Assert.Contains(ReviewReason.MissingRequiredField, review.Reasons);
    }

    [Fact]
    public void Validator_rejects_invalid_event()
    {
        var v = new CreateReviewCommandValidator();
        // Empty tenant is no longer a validation error: it is normalized to the default tenant (ST-003).
        Assert.True(v.Validate(new CreateReviewCommand(Event() with { TenantId = Guid.Empty })).IsValid);
        Assert.False(v.Validate(new CreateReviewCommand(Event() with { DocumentType = "" })).IsValid);
        Assert.False(v.Validate(new CreateReviewCommand(Event() with { ClassificationConfidence = 1.5m })).IsValid);
        Assert.True(v.Validate(new CreateReviewCommand(Event())).IsValid);
    }
}
