using BoldIdp.Application.Ai;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>A value AI filled in is never approved until a person has confirmed, corrected or cleared it, however confident AI was.</summary>
public sealed class AiValueConfirmationTests
{
    private static DocumentExtractionField Ai(string name, string value, decimal confidence = 0.99m, FieldValidationStatus status = FieldValidationStatus.Validated)
    {
        var field = ReviewTestSupport.Field(name, value, confidence, status);
        field.Source = AiFieldExtractionService.AiSource;
        return field;
    }

    private static DocumentExtractionField Rules(string name, string value) => ReviewTestSupport.Field(name, value, 0.99m, FieldValidationStatus.Validated);

    private static void Approve(Review review, params FieldChange[] changes) =>
        review.Approve(ReviewTestSupport.UserA, changes, null, [], ReviewTestSupport.Now);

    private static FieldChange Confirm(DocumentExtractionField f) => new(f.Id, null) { Action = ReviewFieldAction.Validate };

    private static FieldChange Correct(DocumentExtractionField f, string value) => new(f.Id, value) { Action = ReviewFieldAction.Correct };

    [Fact]
    public void Approval_is_refused_while_an_ai_value_is_unconfirmed()
    {
        // Stored as Validated, as in a review that was opened before this rule existed.
        var review = ReviewTestSupport.InReview(Rules("Total", "10"), Ai("Vendor", "ACME"));

        var error = Assert.Throws<ReviewDomainException>(() => Approve(review));

        Assert.Equal(ReviewFailureKind.Validation, error.Kind);
        Assert.Equal("Vendor", Assert.Single(error.UnresolvedFields!).FieldName);
        Assert.Equal("Vendor", Assert.Single(review.GetApprovalBlockers([])).FieldName);
        Assert.Equal(ReviewStatus.InReview, review.ReviewStatus);
    }

    [Fact]
    public void An_ai_value_shows_as_needs_review_and_a_value_from_the_rules_does_not()
    {
        var review = ReviewTestSupport.InReview(Rules("Total", "10"), Ai("Vendor", "ACME"));

        var fields = review.GetEffectiveFields().ToDictionary(f => f.FieldName);

        Assert.Equal("NeedsReview", GetReviewWorkspaceQueryHandler.ReviewState(fields["Vendor"]));
        Assert.Equal("AutoAccepted", GetReviewWorkspaceQueryHandler.ReviewState(fields["Total"]));
        Assert.Equal(1, review.IssueCount);
    }

    [Fact]
    public void Confirming_correcting_or_clearing_every_ai_value_allows_approval()
    {
        var confirmed = Ai("Vendor", "ACME");
        var corrected = Ai("Number", "INV-1");
        var cleared = Ai("Terms", "Net 30");
        var review = ReviewTestSupport.InReview(confirmed, corrected, cleared);

        Approve(review, Confirm(confirmed), Correct(corrected, "INV-2"), Correct(cleared, ""));

        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
        Assert.Equal(["ACME", "INV-2", ""], review.ApprovedData!.Fields.Select(f => f.FieldValue));
    }

    [Fact]
    public void One_unconfirmed_ai_value_of_many_still_blocks()
    {
        var first = Ai("Items[1].Qty", "1");
        var review = ReviewTestSupport.InReview(first, Ai("Items[2].Qty", "2"));

        Assert.Throws<ReviewDomainException>(() => Approve(review, Confirm(first)));
    }

    [Fact]
    public void The_history_says_who_confirmed_and_who_changed_an_ai_value()
    {
        var confirmed = Ai("Vendor", "ACME");
        var corrected = Ai("Number", "INV-1");
        var review = ReviewTestSupport.InReview(confirmed, corrected);

        Approve(review, Confirm(confirmed), Correct(corrected, "INV-2"));

        var validated = Assert.Single(review.DomainEvents.OfType<FieldValidated>());
        Assert.Equal(("Vendor", (Guid?)ReviewTestSupport.UserA, "NeedsReview", "Validated"), (validated.FieldName, validated.ActorId, validated.BeforeStatus, validated.AfterStatus));
        var changed = Assert.Single(review.DomainEvents.OfType<FieldCorrected>());
        Assert.Equal(("Number", (Guid?)ReviewTestSupport.UserA, "INV-1", "INV-2"), (changed.FieldName, changed.ActorId, changed.BeforeValue, changed.AfterValue));
    }

    [Fact]
    public void An_ai_value_starts_as_needs_review_whatever_its_confidence()
    {
        ExtractedFieldDto F(string name, string value, string source) =>
            new() { FieldId = Guid.NewGuid(), FieldName = name, FieldValue = value, Confidence = 0.99, PageNumber = 1, ValidationStatus = value.Length == 0 ? "Missing" : "Validated", Source = source };
        var e = new ExtractionCompletedEvent(ReviewTestSupport.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice", null, null, 0.95m,
            [F("Vendor", "ACME", "AI"), F("Total", "10", "SmartExtractor"), F("Terms", "", "AI")], [], false, DateTime.UtcNow);

        var fields = ReviewReasonEvaluator.Evaluate(e, null, new ReviewThresholds()).Fields.ToDictionary(f => f.FieldName, f => f.ValidationStatus);

        Assert.Equal("NeedsReview", fields["Vendor"]);
        Assert.Equal("Validated", fields["Total"]);
        Assert.Equal("Missing", fields["Terms"]);
    }
}
