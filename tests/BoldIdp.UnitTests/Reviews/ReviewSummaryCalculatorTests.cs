using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

public sealed class ReviewSummaryCalculatorTests
{
    [Fact]
    public void Counts_Sum_To_Total_And_IssueCount_Is_NeedsReview_Plus_Missing()
    {
        var fields = new List<DocumentExtractionField>
        {
            Field("a", "1", 0.9m, FieldValidationStatus.Validated),
            Field("b", "2", 0.5m, FieldValidationStatus.NeedsReview),
            Field("c", "", 0m, FieldValidationStatus.Missing),
            Field("d", "4", 0.7m, FieldValidationStatus.Modified)
        };
        var s = ReviewSummaryCalculator.Calculate(fields);
        Assert.Equal(4, s.TotalFields);
        Assert.Equal(1, s.ValidatedFields);
        Assert.Equal(1, s.NeedsReviewFields);
        Assert.Equal(1, s.MissingFields);
        Assert.Equal(1, s.ModifiedFields);
        Assert.Equal(s.TotalFields, s.ValidatedFields + s.NeedsReviewFields + s.MissingFields + s.ModifiedFields);
        Assert.Equal(2, s.IssueCount);
    }

    [Fact]
    public void Modified_Fields_Are_Not_Issues()
    {
        var s = ReviewSummaryCalculator.Calculate(new[] { Field("a", "1", 0.5m, FieldValidationStatus.Modified) });
        Assert.Equal(0, s.IssueCount);
    }

    [Fact]
    public void Confidence_Excludes_Missing_Fields_And_Rounds_To_Two_Decimals()
    {
        var s = ReviewSummaryCalculator.Calculate(new[]
        {
            Field("a", "1", 0.80m, FieldValidationStatus.Validated),
            Field("b", "2", 0.85m, FieldValidationStatus.Validated),
            Field("c", "3", 0.90m, FieldValidationStatus.Validated),
            Field("m", "", 0m, FieldValidationStatus.Missing)
        });
        Assert.Equal(0.85m, s.OverallConfidence);
        Assert.Equal(4, s.TotalFields);
    }

    [Fact]
    public void Confidence_Rounds_Away_From_Zero_At_Midpoint()
    {
        var s = ReviewSummaryCalculator.Calculate(new[]
        {
            Field("a", "1", 0.80m, FieldValidationStatus.Validated),
            Field("b", "2", 0.85m, FieldValidationStatus.Validated)
        });
        Assert.Equal(0.83m, s.OverallConfidence);
    }

    [Fact]
    public void Confidence_Is_Zero_When_No_Field_Has_A_Value()
    {
        Assert.Equal(0m, ReviewSummaryCalculator.Calculate(new[] { Field("m", "", 0m, FieldValidationStatus.Missing) }).OverallConfidence);
        Assert.Equal(0m, ReviewSummaryCalculator.Calculate(Array.Empty<DocumentExtractionField>()).OverallConfidence);
    }

    [Fact]
    public void Empty_Set_Yields_All_Zero_Counts()
    {
        var s = ReviewSummaryCalculator.Calculate(Array.Empty<DocumentExtractionField>());
        Assert.Equal(new ReviewSummary(0, 0, 0, 0, 0, 0, 0m), s);
    }

    [Theory]
    [InlineData("Validated", FieldValidationStatus.Validated)]
    [InlineData("needsreview", FieldValidationStatus.NeedsReview)]
    [InlineData("PendingReview", FieldValidationStatus.NeedsReview)]
    [InlineData("", FieldValidationStatus.NeedsReview)]
    [InlineData(null, FieldValidationStatus.NeedsReview)]
    [InlineData("Modified", FieldValidationStatus.Modified)]
    public void ParseStatus_Maps_Stored_Values_With_Legacy_Fallback(string? raw, FieldValidationStatus expected) =>
        Assert.Equal(expected, ReviewSummaryCalculator.ParseStatus(raw));
}
