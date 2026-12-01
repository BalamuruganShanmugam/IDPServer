using BoldIdp.Domain.Reviews;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using Xunit;

namespace BoldIdp.UnitTests.Reviews;

public sealed class ReviewEnumTests
{
    [Fact]
    public void ReviewStatus_Has_Exactly_The_Four_Spec_Values() =>
        Assert.Equal(new[] { "NeedsReview", "InReview", "Approved", "Rejected" }, Enum.GetNames<ReviewStatus>());

    [Fact]
    public void FieldValidationStatus_Has_Exactly_The_Four_Spec_Values() =>
        Assert.Equal(new[] { "Validated", "NeedsReview", "Missing", "Modified" }, Enum.GetNames<FieldValidationStatus>());

    [Fact]
    public void ReviewReason_Has_Exactly_The_Five_Spec_Values() =>
        Assert.Equal(
            new[] { "LowConfidence", "MissingRequiredField", "ValidationError", "ClassificationUncertain", "ManualReviewRequired" },
            Enum.GetNames<ReviewReason>());
}
