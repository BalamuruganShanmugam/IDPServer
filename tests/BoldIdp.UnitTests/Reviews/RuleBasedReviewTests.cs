using System.Text.Json;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.SchemaPackages;
using DocumentExtractionField = BoldIdp.Domain.DocumentExtractionField;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>
/// FR-7D.7: the rules configured in the Schema tab are enforced in review. A failing error rule refuses approval unless a reviewer with
/// Review.Override gives a reason (audited); warnings never block; the field's own confidence threshold is the only confidence setting.
/// </summary>
public sealed class RuleBasedReviewTests
{
    private static readonly ApprovalRuleIssue Error = new("InvoiceNumber", "inv-pattern", "pattern", "error", "Invoice number must start with INV-2.");
    private static readonly ApprovalRuleIssue Warning = new("VendorName", "vendor-check", "expression", "warning", "Vendor looks unusual.");

    // ---- Approve gate (domain) ----

    [Fact]
    public void A_Failing_Error_Rule_Refuses_Approval_And_Carries_The_Issues()
    {
        var review = InReview();
        var ex = Assert.Throws<ReviewDomainException>(() =>
            review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now, ruleCheck: _ => [Error]));

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Equal("inv-pattern", Assert.Single(ex.RuleIssues).RuleId);
        Assert.NotEqual(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Warnings_Never_Block_Approval()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now, ruleCheck: _ => [Warning]);

        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
        Assert.Empty(review.DomainEvents.OfType<ReviewApprovalOverridden>());
    }

    [Fact]
    public void An_Override_Approves_Despite_Error_Rules_And_Raises_The_Override_Before_Completion()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now, ruleCheck: _ => [Error, Warning], approvalOverride: new ApprovalOverride("Vendor confirmed by phone"));

        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
        var events = review.DomainEvents.ToList();
        var overridden = Assert.Single(events.OfType<ReviewApprovalOverridden>());
        Assert.Equal("Vendor confirmed by phone", overridden.Reason);
        Assert.Equal("inv-pattern", Assert.Single(overridden.Issues).RuleId);
        // Audited before ReviewCompleted is published, so the export step sees the override.
        Assert.True(events.IndexOf(overridden) < events.FindIndex(e => e is ReviewCompleted));
    }

    [Fact]
    public void An_Override_With_No_Failing_Rule_Is_Not_Audited_As_An_Override()
    {
        var review = InReview();
        review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now, ruleCheck: _ => [], approvalOverride: new ApprovalOverride("not needed"));
        Assert.Empty(review.DomainEvents.OfType<ReviewApprovalOverridden>());
    }

    [Fact]
    public void The_Rule_Check_Sees_The_Values_Being_Approved_So_A_Correction_Clears_The_Error()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        IReadOnlyList<ApprovalRuleIssue> Check(IReadOnlyList<DocumentExtractionField> values) =>
            values.Single(f => f.Id == invoice.Id).FieldValue!.StartsWith("INV-2", StringComparison.Ordinal) ? [] : [Error];

        var changes = ResolveAll(review).Select(c => c.FieldId == invoice.Id ? new FieldChange(invoice.Id, "INV-200") : c).ToArray();
        review.Approve(UserA, changes, null, Array.Empty<string>(), Now, ruleCheck: Check);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Preview_Applies_Unsaved_Changes_Without_Changing_The_Review()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        var preview = review.PreviewEffectiveFields([new FieldChange(invoice.Id, "INV-200")]);

        Assert.Equal("INV-200", preview.Single(f => f.Id == invoice.Id).FieldValue);
        Assert.Equal("INV-1", review.GetEffectiveFields().Single(f => f.Id == invoice.Id).FieldValue);
        Assert.Empty(review.DomainEvents);
    }

    // ---- Problem details and audit ----

    [Fact]
    public void A_Rule_Refusal_Maps_To_422_With_The_Rule_Issues()
    {
        var problem = ReviewProblemMapper.Map(new ReviewDomainException(ReviewFailureKind.Validation, "Review cannot be approved while validation rules fail.", ruleIssues: [Error]), "/x", null);

        Assert.Equal(422, problem.Status);
        Assert.Equal("ValidationRulesFailed", problem.Extensions["code"]);
        var issues = JsonSerializer.SerializeToElement(problem.Extensions["ruleIssues"]);
        Assert.Equal("inv-pattern", issues[0].GetProperty("ruleId").GetString());
        Assert.Equal("error", issues[0].GetProperty("severity").GetString());
    }

    [Fact]
    public void The_Override_Audit_Entry_Records_The_Reason_And_Rule_Ids_But_No_Field_Values()
    {
        var entry = ReviewAuditMapper.ToAudit(new ReviewApprovalOverridden(Guid.NewGuid(), Tenant, UserA, "Vendor confirmed by phone", [Error], Now), "corr-1");

        Assert.Equal(nameof(ReviewApprovalOverridden), entry.EventType);
        Assert.Equal("Vendor confirmed by phone", entry.Metadata["reason"]);
        Assert.Equal("inv-pattern@InvoiceNumber", entry.Metadata["ruleIssues"]);
        Assert.DoesNotContain(entry.Metadata.Values, v => v.Contains("INV-1", StringComparison.Ordinal));
    }

    // ---- Rule engine ----

    private static FieldDefinition Leaf(string name, int order) =>
        new(name, FieldDataType.String, false, null, order);

    private static ValidationRuleDefinition Rule(string field, ValidationRuleType type, object? parameters = null, int? minimumConfidence = null) =>
        new($"r{Guid.NewGuid():N}", "rule", null, field, type,
            parameters is null ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(parameters)), null,
            minimumConfidence: minimumConfidence);

    private static ValidationFieldInput F(string name, string value, decimal confidence = 0.99m) => new(name, value, confidence);

    [Theory]
    [InlineData("past", 1, "datePast")]
    [InlineData("future", -1, "dateFuture")]
    public void A_Date_Rule_Checks_Past_Or_Future(string mode, int daysFromToday, string code)
    {
        var schema = new SchemaDefinition("Invoice", "Invoice", [Leaf("InvoiceDate", 1)]);
        var value = DateTime.UtcNow.Date.AddDays(daysFromToday).ToString("yyyy-MM-dd");
        var v = ValidationRuleEngine.Evaluate([Rule("InvoiceDate", ValidationRuleType.Date, new { mode })], [F("InvoiceDate", value)], schema);
        Assert.Equal(code, Assert.Single(v).Code);

        var today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        Assert.Empty(ValidationRuleEngine.Evaluate([Rule("InvoiceDate", ValidationRuleType.Date, new { mode })], [F("InvoiceDate", today)], schema));
    }

    [Fact]
    public void Schema_Expression_Rules_Run_In_Review_With_Their_Severity()
    {
        var schema = new SchemaDefinition("Invoice", "Invoice", [Leaf("Net", 1), Leaf("Tax", 2), Leaf("Total", 3)],
        [
            new SchemaRuleDefinition("totals", SchemaRuleType.CrossFieldValidation, SchemaRuleSeverity.Error, "Net + Tax == Total", "Net plus tax must equal the total."),
            new SchemaRuleDefinition("big", SchemaRuleType.CustomExpression, SchemaRuleSeverity.Warning, "Total < 1000", "Total is unusually high."),
        ]);

        var v = ValidationRuleEngine.Evaluate([], [F("Net", "900"), F("Tax", "200"), F("Total", "1000")], schema);
        Assert.Equal(ValidationSeverity.Error, v.Single(x => x.RuleId == "totals").Severity);
        Assert.Equal(ValidationSeverity.Warning, v.Single(x => x.RuleId == "big").Severity);
        Assert.Empty(ValidationRuleEngine.Evaluate([], [F("Net", "800"), F("Tax", "100"), F("Total", "900")], schema));
    }

    [Fact]
    public void A_Rules_Minimum_Confidence_No_Longer_Raises_An_Issue_The_Field_Threshold_Decides()
    {
        var schema = new SchemaDefinition("Invoice", "Invoice", [Leaf("InvoiceNumber", 1)]);
        var v = ValidationRuleEngine.Evaluate([Rule("InvoiceNumber", ValidationRuleType.Required, minimumConfidence: 95)], [F("InvoiceNumber", "INV-1", 0.40m)], schema);
        Assert.Empty(v);
    }

    // Issue 1 (user scenario): two expression rules on a normal invoice, with values as the extractor returns them.
    [Theory]
    [InlineData("2024-02-15", "2024-03-15", "$12,600.00", "$1,008.00", "$13,608.00")]
    [InlineData("Feb 15, 2024", "March 15, 2024", "12,600.00", "1,008.00", "13,608.00")]
    [InlineData("02/15/2024", "03/15/2024", "USD 12,600.00", "USD 1,008.00", "USD 13,608.00")]
    [InlineData("2024-02-15", "2024-03-15", "€12.600,00", "€1.008,00", "€13.608,00")]
    public void Invoice_rules_give_one_error_and_one_warning(string invoiceDate, string dueDate, string subtotal, string tax, string total)
    {
        FieldDefinition F(string name, int order) => new(name, FieldDataType.String, false, null, order);
        var schema = new SchemaDefinition("Invoice Processing", "Invoice",
            [F("InvoiceDate", 1), F("DueDate", 2), F("SubtotalAmount", 3), F("TaxAmount", 4), F("TotalAmount", 5), F("VendorName", 6)],
            [
                new SchemaRuleDefinition("invoice-date-before-due-date", SchemaRuleType.CrossFieldValidation, SchemaRuleSeverity.Error, "invoiceDate > dueDate", "Invoice Date must be before Due Date"),
                new SchemaRuleDefinition("invoice-total", SchemaRuleType.CrossFieldValidation, SchemaRuleSeverity.Warning, "subtotalAmount + taxAmount != totalAmount", "Total amount mismatch"),
            ]);
        ValidationFieldInput V(string name, string value) => new(name, value, 0.99m);

        var issues = ValidationRuleEngine.Evaluate([],
            [V("Invoice Date", invoiceDate), V("Due Date", dueDate), V("Subtotal Amount", subtotal), V("Tax Amount", tax), V("Total Amount", total), V("Vendor Name", "")], schema);

        Assert.Equal([("Invoice Date must be before Due Date", ValidationSeverity.Error)], issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => (i.Message, i.Severity)));
        Assert.Equal([("Total amount mismatch", ValidationSeverity.Warning)], issues.Where(i => i.Severity == ValidationSeverity.Warning).Select(i => (i.Message, i.Severity)));
    }
}
