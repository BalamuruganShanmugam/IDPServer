using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class AutoApprovalEvaluatorTests
{
    private static SchemaDefinition Schema(params BoldIdp.Domain.SchemaPackages.FieldDefinition[] fields) => new("Test", "Test", fields);

    private static BoldIdp.Domain.SchemaPackages.FieldDefinition Field(string name, bool required, int? threshold = null) =>
        new(name, FieldDataType.String, required, null, 0, confidenceThreshold: threshold);

    private static (string, string?, decimal) F(string name, string? value, decimal confidence) => (name, value, confidence);

    [Fact]
    public void All_mandatory_fields_present_and_confident_approves()
    {
        var schema = Schema(Field("Invoice Number", true, 80), Field("Total", true));
        var result = AutoApprovalEvaluator.Evaluate(schema, [F("Invoice Number", "A1", 0.85m), F("Total", "10", 0.95m)]);
        Assert.True(result.AutoApprove);
    }

    [Fact]
    public void Empty_mandatory_value_goes_to_review()
    {
        var result = AutoApprovalEvaluator.Evaluate(Schema(Field("Total", true)), [F("Total", "", 0.99m)]);
        Assert.False(result.AutoApprove);
    }

    [Fact]
    public void Absent_mandatory_field_goes_to_review()
    {
        Assert.False(AutoApprovalEvaluator.Evaluate(Schema(Field("Total", true)), []).AutoApprove);
    }

    [Theory]
    [InlineData(0.79, false)]
    [InlineData(0.80, true)]
    public void Configured_threshold_is_inclusive(double confidence, bool approved)
    {
        var result = AutoApprovalEvaluator.Evaluate(Schema(Field("Total", true, 80)), [F("Total", "1", (decimal)confidence)]);
        Assert.Equal(approved, result.AutoApprove);
    }

    [Theory]
    [InlineData(0.84, false)]
    [InlineData(0.85, true)]
    [InlineData(95, true)]
    public void Missing_threshold_defaults_to_eighty_five_percent(double confidence, bool approved)
    {
        var result = AutoApprovalEvaluator.Evaluate(Schema(Field("Total", true)), [F("Total", "1", (decimal)confidence)]);
        Assert.Equal(approved, result.AutoApprove);
    }

    [Fact]
    public void Optional_fields_never_affect_the_decision()
    {
        var schema = Schema(Field("Total", true), Field("Notes", false, 99));
        Assert.True(AutoApprovalEvaluator.Evaluate(schema, [F("Total", "1", 0.95m), F("Notes", "", 0.1m)]).AutoApprove);
    }

    // A schema with no mandatory fields is judged on the fields it found (an all-optional schema used to approve everything).

    [Fact]
    public void No_mandatory_fields_and_low_confidence_values_go_to_review()
    {
        var schema = Schema(Field("Invoice", false), Field("Date", false), Field("BillTo", false));
        var result = AutoApprovalEvaluator.Evaluate(schema, [F("Invoice", "INV-1", 0.18m), F("Date", "12/18/2024", 0.18m)]);
        Assert.False(result.AutoApprove);
    }

    [Fact]
    public void No_mandatory_fields_and_no_values_go_to_review()
    {
        var schema = Schema(Field("Invoice", false), Field("Date", false));
        Assert.False(AutoApprovalEvaluator.Evaluate(schema, [F("Phone", "123", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void No_mandatory_fields_and_every_found_value_confident_approves()
    {
        var schema = Schema(Field("Invoice", false), Field("Date", false, 80), Field("BillTo", false));
        var result = AutoApprovalEvaluator.Evaluate(schema, [F("Invoice", "INV-1", 0.95m), F("Date", "12/18/2024", 0.85m)]);
        Assert.True(result.AutoApprove);
    }

    [Fact]
    public void No_schema_goes_to_review()
    {
        Assert.False(AutoApprovalEvaluator.Evaluate(null, [F("Total", "1", 1m)]).AutoApprove);
    }

    // A document no schema recognised lands on the Document Classifier (type Unknown) and always goes to review.
    private static readonly SystemSchemaPackageLibrary Library = new();

    private static SchemaPackage WithAllOptional(SchemaPackage p, string documentType) =>
        new(p.Metadata, documentType, p.SchemaName, new SchemaDefinition(p.SchemaName, documentType, [Field("Total", false)]), p.Classifier,
            p.Documentation, p.Mappings, [], p.ValidationRules, p.TestAssetFiles, p.ReviewSettings);

    [Fact]
    public void A_document_classified_as_Unknown_is_never_auto_approved()
    {
        // Every field confident: the field check alone would approve.
        var package = WithAllOptional(Library.FindByDocumentType("Invoice")!, "Invoice");
        Assert.True(AutoApprovalEvaluator.Evaluate(package.Schema, [F("Total", "10", 0.99m)]).AutoApprove);

        var result = AutoApprovalEvaluator.Evaluate("Unknown", package, [F("Total", "10", 0.99m)]);
        Assert.False(result.AutoApprove);
        Assert.Contains(AutoApprovalEvaluator.UnclassifiedReason, result.Reasons);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" unknown ")]
    public void A_missing_or_Unknown_type_is_unclassified(string? type) =>
        Assert.False(AutoApprovalEvaluator.Evaluate(type, WithAllOptional(Library.FindByDocumentType("Invoice")!, "Invoice"), [F("Total", "10", 0.99m)]).AutoApprove);

    [Fact]
    public void A_document_extracted_with_an_Unknown_schema_is_never_auto_approved()
    {
        // The Document Classifier, or an older custom copy of it, even when edited so every field matches.
        var classifier = WithAllOptional(Library.FindByDocumentType("Unknown")!, "Unknown");
        Assert.False(AutoApprovalEvaluator.Evaluate("Other", classifier, [F("Total", "10", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void A_classified_document_is_still_judged_on_its_fields()
    {
        // A clone of the Document Classifier has the type "Other" and is auto approved like any other schema.
        // Built-in schemas ask for a manual review (0001), so that is off here: this test is about the fields.
        var clone = WithAllOptional(Library.FindByDocumentType("Unknown")!, "Other").WithReviewSettings(null);
        Assert.True(AutoApprovalEvaluator.Evaluate("Other", clone, [F("Total", "10", 0.99m)]).AutoApprove);
        Assert.False(AutoApprovalEvaluator.Evaluate("Other", clone, [F("Total", "10", 0.50m)]).AutoApprove);
    }

    // 0001: a table column that should have values and is empty in every row sends the document to review.

    [Theory]
    [InlineData("SmartExtractor", "10", true)]
    [InlineData("AI", "10", false)]
    [InlineData("AI", "", true)]
    public void A_document_with_a_value_from_ai_is_never_approved_automatically(string source, string value, bool approve)
    {
        var fields = new[]
        {
            new Domain.ExtractedField { Name = "Total", Value = "10", Confidence = 0.99m, Source = "SmartExtractor" },
            new Domain.ExtractedField { Name = "Items.Description", Value = "Pens", Confidence = 0.99m, Source = "SmartExtractor" },
            new Domain.ExtractedField { Name = "Items.Description", Value = value, Confidence = 0.99m, Source = source },
        };
        var type = new Domain.ClassificationResult(Guid.NewGuid(), "Invoice", 0.99m, "m", "1", "Completed", ["Invoice"]);

        var result = AutoApprovalEvaluator.Evaluate(type, WithItems(false), fields);

        Assert.Equal(approve, result.AutoApprove);
        Assert.Equal(!approve, result.Reasons.Contains(AutoApprovalEvaluator.AiValueReason));
    }

    private static SchemaPackage WithItems(bool amountRequired) =>
        With(Library.FindByDocumentType("Invoice")!, new SchemaDefinition("Test", "Invoice",
        [
            Field("Total", true),
            new("Items", FieldDataType.Table, false, null, 1, children:
            [
                new("Description", FieldDataType.String, false, null, 0),
                new("Amount", FieldDataType.Number, amountRequired, null, 1),
            ]),
        ]));

    private static SchemaPackage With(SchemaPackage p, SchemaDefinition schema, IEnumerable<ValidationRuleDefinition>? rules = null, ReviewSettingsDefinition? review = null) =>
        new(p.Metadata, schema.DocumentType, p.SchemaName, schema, p.Classifier, p.Documentation, p.Mappings, [], rules, p.TestAssetFiles, review);

    [Fact]
    public void A_required_table_column_empty_in_every_row_goes_to_review()
    {
        var result = AutoApprovalEvaluator.Evaluate("Invoice", WithItems(true), [F("Total", "10", 0.99m), F("Items.Description", "Pens", 0.99m), F("Items.Description", "Paper", 0.99m)]);

        Assert.False(result.AutoApprove);
        Assert.Contains(result.Reasons, r => r.Contains("Items.Amount", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Items.Amount", "")]
    [InlineData("Amount balance", "25.00")]
    public void An_optional_table_column_printed_in_the_document_but_empty_in_every_row_goes_to_review(string name, string value)
    {
        // The heading was matched but its cells are empty, or it was read as part of a heading that fits no column.
        var result = AutoApprovalEvaluator.Evaluate("Invoice", WithItems(false), [F("Total", "10", 0.99m), F("Items.Description", "Pens", 0.99m), F(name, value, 0.99m)]);

        Assert.False(result.AutoApprove);
        Assert.Contains(result.Reasons, r => r.Contains("Items.Amount", StringComparison.Ordinal));
    }

    // 0001: a broken Error rule and "Require manual review" of the schema both stop auto approval.

    private static readonly SchemaDefinition TotalOnly = new("Test", "Invoice", [Field("Total", true)]);

    private static ValidationRuleDefinition MaxTotal(ValidationSeverity severity, bool enabled = true) =>
        new("max-total", "Max total", null, "Total", ValidationRuleType.MaxValue, new Dictionary<string, System.Text.Json.JsonElement> { ["value"] = System.Text.Json.JsonSerializer.SerializeToElement(100) },
            "Total is too high.", enabled, severity);

    [Fact]
    public void A_document_that_breaks_an_error_rule_is_never_auto_approved()
    {
        var package = With(Library.FindByDocumentType("Invoice")!, TotalOnly, [MaxTotal(ValidationSeverity.Error)]);

        var result = AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "500", 0.99m)]);

        Assert.False(result.AutoApprove);
        Assert.Contains(result.Reasons, r => r.Contains("Total is too high.", StringComparison.Ordinal));
        Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "50", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void A_broken_warning_or_disabled_rule_does_not_stop_auto_approval()
    {
        foreach (var rule in new[] { MaxTotal(ValidationSeverity.Warning), MaxTotal(ValidationSeverity.Error, enabled: false) })
        {
            var package = With(Library.FindByDocumentType("Invoice")!, TotalOnly, [rule]);
            Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "500", 0.99m)]).AutoApprove);
        }
    }

    [Fact]
    public void A_document_that_breaks_an_error_rule_of_the_schema_itself_is_never_auto_approved()
    {
        var schema = new SchemaDefinition("Test", "Invoice", [Field("Total", true)],
            [new SchemaRuleDefinition("positive", SchemaRuleType.NumericValidation, SchemaRuleSeverity.Error, "total >= 0", "Total cannot be negative.")]);
        var package = With(Library.FindByDocumentType("Invoice")!, schema);

        Assert.False(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "-5", 0.99m)]).AutoApprove);
        Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "5", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void Text_in_a_number_field_goes_to_review_as_a_person_could_not_approve_it()
    {
        var package = With(Library.FindByDocumentType("Invoice")!, new SchemaDefinition("Test", "Invoice", [new("Total", FieldDataType.Number, true, null, 0)]));

        Assert.False(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "abc", 0.99m)]).AutoApprove);
        Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "INR 10.00", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void A_schema_that_requires_manual_review_is_never_auto_approved()
    {
        var package = With(Library.FindByDocumentType("Invoice")!, TotalOnly, review: new ReviewSettingsDefinition(RequireManualReview: true));

        var result = AutoApprovalEvaluator.Evaluate("Invoice", package, [F("Total", "10", 0.99m)]);

        Assert.False(result.AutoApprove);
        Assert.Contains(AutoApprovalEvaluator.ManualReviewReason, result.Reasons);
    }

    [Fact]
    public void Every_built_in_schema_is_auto_approved_when_required_fields_and_confidence_are_met()
    {
        foreach (var package in Library.GetAll().Where(p => p.DocumentType != "Unknown"))
        {
            var simple = With(package, new SchemaDefinition(package.SchemaName, package.DocumentType, [Field("Total", true)]));
            Assert.True(AutoApprovalEvaluator.Evaluate(package.DocumentType, simple, [F("Total", "10", 0.85m)]).AutoApprove, package.SchemaName);
            Assert.False(AutoApprovalEvaluator.Evaluate(package.DocumentType, simple, [F("Total", "10", 0.84m)]).AutoApprove, package.SchemaName);
            Assert.False(AutoApprovalEvaluator.Evaluate(package.DocumentType, simple, [F("Total", "", 0.99m)]).AutoApprove, package.SchemaName);
        }
    }

    [Fact]
    public void An_optional_table_column_the_document_does_not_have_does_not_stop_auto_approval()
    {
        Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", WithItems(false), [F("Total", "10", 0.99m), F("Items.Description", "Pens", 0.99m)]).AutoApprove);
    }

    [Fact]
    public void A_table_column_with_a_value_in_one_row_does_not_stop_auto_approval()
    {
        Assert.True(AutoApprovalEvaluator.Evaluate("Invoice", WithItems(true),
            [F("Total", "10", 0.99m), F("Items.Description", "Pens", 0.99m), F("Items.Description", "Paper", 0.99m), F("Items.Amount", "", 0.99m), F("Items.Amount", "5.00", 0.99m)]).AutoApprove);
    }
}
