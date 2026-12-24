using BoldIdp.Application.Monitoring;
using Xunit;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>TASK-0013 R1-R4: schema extraction accuracy from review corrections and the health label.</summary>
public sealed class SchemaHealthTests
{
    private static DecidedReviewRow Review(bool approved, params ReviewedFieldRow[] fields) =>
        new(Guid.NewGuid(), approved, false, true, "Invoice", null, DateTimeOffset.UnixEpoch, fields);

    private static ReviewedFieldRow Ok => new("F", false);
    private static ReviewedFieldRow Modified => new("F", true);
    private static ReviewedFieldRow FilledIn => new("F", true);
    private static ReviewedFieldRow EmptyBoth => new("F", false, true);

    [Fact]
    public void Accuracy_Counts_Verified_Correct_And_Modified_Or_Filled_In_Incorrect()
    {
        var accuracy = MetricDefinitions.SchemaAccuracy([Review(true, Ok, Ok, Modified, FilledIn)]);
        Assert.Equal(50.0, accuracy);
    }

    [Fact]
    public void Accuracy_Leaves_Out_Fields_Empty_Before_And_After_Review()
    {
        Assert.Equal(100.0, MetricDefinitions.SchemaAccuracy([Review(true, Ok, EmptyBoth, EmptyBoth)]));
    }

    [Fact]
    public void Accuracy_Leaves_Out_Rejected_Reviews()
    {
        Assert.Equal(100.0, MetricDefinitions.SchemaAccuracy([Review(true, Ok), Review(false, Modified, Modified)]));
    }

    [Fact]
    public void Accuracy_Is_Null_Without_Reviewed_Fields()
    {
        Assert.Null(MetricDefinitions.SchemaAccuracy([]));
    }

    [Theory]
    [InlineData(100, 4, SchemaHealthLabel.InsufficientData)]
    [InlineData(10, 4, SchemaHealthLabel.InsufficientData)]
    [InlineData(80, 5, SchemaHealthLabel.Healthy)]
    [InlineData(79.9, 5, SchemaHealthLabel.NeedsAttention)]
    [InlineData(50, 5, SchemaHealthLabel.NeedsAttention)]
    [InlineData(49.9, 5, SchemaHealthLabel.Unhealthy)]
    [InlineData(0, 9, SchemaHealthLabel.Unhealthy)]
    public void Label_Follows_The_Thresholds(double accuracy, int reviewed, SchemaHealthLabel expected)
    {
        Assert.Equal(expected, MetricDefinitions.SchemaHealth(accuracy, reviewed));
    }

    [Fact]
    public void Label_Is_Insufficient_Data_Without_Accuracy()
    {
        Assert.Equal(SchemaHealthLabel.InsufficientData, MetricDefinitions.SchemaHealth(null, 10));
    }
}
