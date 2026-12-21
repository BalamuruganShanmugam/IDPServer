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
    [InlineData(0.89, false)]
    [InlineData(0.90, true)]
    [InlineData(95, true)]
    public void Missing_threshold_defaults_to_ninety_percent(double confidence, bool approved)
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
        var clone = WithAllOptional(Library.FindByDocumentType("Unknown")!, "Other");
        Assert.True(AutoApprovalEvaluator.Evaluate("Other", clone, [F("Total", "10", 0.99m)]).AutoApprove);
        Assert.False(AutoApprovalEvaluator.Evaluate("Other", clone, [F("Total", "10", 0.50m)]).AutoApprove);
    }
}
