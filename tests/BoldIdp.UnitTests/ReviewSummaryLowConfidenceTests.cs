using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ReviewSummaryLowConfidenceTests
{
    private static DocumentExtractionField F(string value, decimal confidence, string status = "Validated") =>
        new() { FieldName = "f", FieldValue = value, Confidence = confidence, ValidationStatus = status };

    [Fact]
    public void Counts_only_fields_with_a_value_below_the_threshold()
    {
        var summary = ReviewSummaryCalculator.Calculate(new[]
        {
            F("a", 0.95m), F("b", 0.79m), F("c", 0.10m), F("", 0.0m, "Missing")
        });

        Assert.Equal(2, summary.LowConfidenceFields);
    }

    [Fact]
    public void Threshold_is_configurable()
    {
        var summary = ReviewSummaryCalculator.Calculate(new[] { F("a", 0.95m), F("b", 0.85m) }, 0.90m);
        Assert.Equal(1, summary.LowConfidenceFields);
    }

    [Theory]
    [InlineData(0.925, 92.5)]
    [InlineData(1, 100)]
    [InlineData(0, 0)]
    [InlineData(1.5, 100)]
    public void Api_confidence_is_0_to_100(double internalValue, double expected) =>
        Assert.Equal((decimal)expected, ConfidenceScale.ToPercent((decimal)internalValue));

    [Fact]
    public void Summary_dto_converts_overall_confidence_and_carries_low_confidence_count()
    {
        var dto = ReviewSummaryDto.From(ReviewSummaryCalculator.Calculate(new[] { F("a", 0.9m), F("b", 0.5m) }));
        Assert.Equal(70m, dto.OverallConfidence);
        Assert.Equal(1, dto.LowConfidenceFields);
    }
}
