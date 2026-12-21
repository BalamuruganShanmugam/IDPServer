using BoldIdp.Application.Monitoring;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>FEAT-0001 R1.3, R3.1, R6.2, R6.3, R9.3-R9.8 (ST-011 metric definitions).</summary>
public sealed class MetricDefinitionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Rate_Is_Null_When_There_Is_No_Data()
    {
        Assert.Null(MetricDefinitions.Rate(0, 0));
        Assert.Null(MetricDefinitions.Rate(5, 0));
    }

    [Fact]
    public void Rate_Is_Percent_With_One_Decimal()
    {
        Assert.Equal(66.7, MetricDefinitions.Rate(2, 3));
        Assert.Equal(100.0, MetricDefinitions.Rate(4, 4));
        Assert.Equal(0.0, MetricDefinitions.Rate(0, 4));
    }

    [Fact]
    public void Stp_Counts_Completed_Without_Review_And_Approved_Uncorrected_But_Not_Corrected_Or_Rejected()
    {
        var finished = new[]
        {
            new FinishedDocument(DocumentStatus.Completed, HasReview: false, ReviewApproved: false, ReviewCorrected: false),
            new FinishedDocument(DocumentStatus.Completed, HasReview: true, ReviewApproved: true, ReviewCorrected: false),
            new FinishedDocument(DocumentStatus.Completed, HasReview: true, ReviewApproved: true, ReviewCorrected: true),
            new FinishedDocument(DocumentStatus.Rejected, HasReview: true, ReviewApproved: false, ReviewCorrected: false),
        };

        Assert.Equal(50.0, MetricDefinitions.StraightThroughRate(finished));
    }

    [Fact]
    public void Stp_Is_Null_When_Nothing_Finished()
    {
        Assert.Null(MetricDefinitions.StraightThroughRate(Array.Empty<FinishedDocument>()));
    }

    [Fact]
    public void Classifier_Field_And_No_Correction_Rates_Use_Reviewed_Data()
    {
        var reviews = new[]
        {
            new ReviewedDocument(Approved: true, TypeOverridden: false, ReviewedFields: 10, CorrectedFields: 0),
            new ReviewedDocument(Approved: true, TypeOverridden: true, ReviewedFields: 10, CorrectedFields: 2),
            new ReviewedDocument(Approved: false, TypeOverridden: false, ReviewedFields: 5, CorrectedFields: 5),
            new ReviewedDocument(Approved: true, TypeOverridden: false, ReviewedFields: 0, CorrectedFields: 0),
        };

        Assert.Equal(75.0, MetricDefinitions.ClassifierAccuracy(reviews));
        // Rejected reviews are not part of field accuracy: 18 of 20 fields kept.
        Assert.Equal(90.0, MetricDefinitions.FieldAccuracy(reviews));
        // 2 of 3 approved reviews changed nothing.
        Assert.Equal(66.7, MetricDefinitions.DocumentsWithoutCorrections(reviews));
    }

    [Fact]
    public void ClassifierAccuracy_counts_rejected_and_unclassified()
    {
        var reviews = new[]
        {
            new ReviewedDocument(Approved: true, TypeOverridden: false, ReviewedFields: 1, CorrectedFields: 0, Classified: true),
            new ReviewedDocument(Approved: false, TypeOverridden: false, ReviewedFields: 0, CorrectedFields: 0, Classified: true),
            new ReviewedDocument(Approved: false, TypeOverridden: true, ReviewedFields: 0, CorrectedFields: 0, Classified: true),
            new ReviewedDocument(Approved: true, TypeOverridden: false, ReviewedFields: 1, CorrectedFields: 0, Classified: false),
        };

        // Correct: the two classified, not overridden. Unclassified and overridden are wrong.
        Assert.Equal(50.0, MetricDefinitions.ClassifierAccuracy(reviews));
    }

    [Fact]
    public void FieldAccuracy_ignores_rejected_reviews_and_counts_each_field_once()
    {
        var reviews = new[]
        {
            new ReviewedDocument(Approved: true, TypeOverridden: false, ReviewedFields: 4, CorrectedFields: 1),
            new ReviewedDocument(Approved: false, TypeOverridden: false, ReviewedFields: 4, CorrectedFields: 4),
        };

        Assert.Equal(75.0, MetricDefinitions.FieldAccuracy(reviews));
    }

    [Fact]
    public void Review_Rates_Are_Null_Without_Reviews()
    {
        var none = Array.Empty<ReviewedDocument>();
        Assert.Null(MetricDefinitions.ClassifierAccuracy(none));
        Assert.Null(MetricDefinitions.FieldAccuracy(none));
        Assert.Null(MetricDefinitions.DocumentsWithoutCorrections(none));
    }

    [Theory]
    [InlineData(DocumentStatus.Uploaded, ProcessingStage.Registered, PipelineStage.Ingest)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.Queued, PipelineStage.Ingest)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.OCRProcessing, PipelineStage.Ingest)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.OCRCompleted, PipelineStage.Ingest)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.ClassificationProcessing, PipelineStage.Classify)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.ClassificationCompleted, PipelineStage.Classify)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, PipelineStage.Extract)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.ExtractionCompleted, PipelineStage.Extract)]
    [InlineData(DocumentStatus.Processing, ProcessingStage.ValidationRequired, PipelineStage.Validate)]
    [InlineData(DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted, PipelineStage.Review)]
    [InlineData(DocumentStatus.ReviewRequired, ProcessingStage.InReview, PipelineStage.Review)]
    public void Stage_Mapping(DocumentStatus status, ProcessingStage stage, PipelineStage expected) =>
        Assert.Equal(expected, MetricDefinitions.StageOf(status, stage));

    [Theory]
    [InlineData(DocumentStatus.Completed, ProcessingStage.Completed)]
    [InlineData(DocumentStatus.Ready, ProcessingStage.ExtractionCompleted)]
    [InlineData(DocumentStatus.Failed, ProcessingStage.Failed)]
    [InlineData(DocumentStatus.Rejected, ProcessingStage.Rejected)]
    [InlineData(DocumentStatus.Archived, ProcessingStage.Completed)]
    public void Finished_Or_Failed_Documents_Are_Not_In_A_Live_Stage(DocumentStatus status, ProcessingStage stage) =>
        Assert.Null(MetricDefinitions.StageOf(status, stage));

    [Theory]
    [InlineData(PipelineStage.Ingest, true)]
    [InlineData(PipelineStage.Classify, true)]
    [InlineData(PipelineStage.Extract, true)]
    [InlineData(PipelineStage.Validate, true)]
    [InlineData(PipelineStage.Review, false)]
    [InlineData(PipelineStage.Export, false)]
    public void Queue_Holds_Only_Documents_Still_Processing(PipelineStage stage, bool queued) =>
        Assert.Equal(queued, MetricDefinitions.IsQueued(stage));

    [Theory]
    [InlineData(99, 0, false)]
    [InlineData(100, 0, true)]
    [InlineData(101, 0, true)]
    [InlineData(150, 1, false)]
    public void Stuck_When_Queue_At_Threshold_And_Nothing_Finished(int queue, int finishedInWindow, bool stuck)
    {
        var options = new MonitoringOptions { StuckQueueThreshold = 100, StuckWindowMinutes = 10 };
        Assert.Equal(stuck ? MonitorHealth.Stuck : MonitorHealth.Healthy, MetricDefinitions.Health(queue, finishedInWindow, options));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public void Stuck_Window_Counts_Finishes_Inside_The_Window(int minutesAgo, bool finishedInWindow)
    {
        var options = new MonitoringOptions { StuckQueueThreshold = 100, StuckWindowMinutes = 10 };
        var windowStart = MetricDefinitions.StuckWindowStart(Now, options);
        Assert.Equal(finishedInWindow, Now.AddMinutes(-minutesAgo) > windowStart);
    }

    [Fact]
    public void Review_Estimate_Uses_Median_Of_Recent_Reviews()
    {
        var durations = new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(2) };
        Assert.Equal(20, MetricDefinitions.EstimatedReviewMinutes(10, durations));

        var even = new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3) };
        Assert.Equal(20, MetricDefinitions.EstimatedReviewMinutes(10, even));
    }

    [Fact]
    public void Review_Estimate_Falls_Back_To_Three_Minutes_Without_History()
    {
        Assert.Equal(12, MetricDefinitions.EstimatedReviewMinutes(4, Array.Empty<TimeSpan>()));
        Assert.Equal(0, MetricDefinitions.EstimatedReviewMinutes(0, Array.Empty<TimeSpan>()));
    }

    [Fact]
    public void Buckets_Fill_Every_Day_With_Zero()
    {
        var from = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
        var values = new Dictionary<DateTimeOffset, double> { [from.AddDays(2)] = 4 };

        var points = MetricDefinitions.FillBuckets(from, 7, TimeInterval.Day, values);

        Assert.Equal(7, points.Count);
        Assert.Equal(from, points[0].Bucket);
        Assert.Equal(4, points[2].Value);
        Assert.All(points.Where((_, i) => i != 2), p => Assert.Equal(0, p.Value));
    }

    [Fact]
    public void Buckets_Fill_Every_Hour()
    {
        var from = new DateTimeOffset(2026, 11, 26, 6, 0, 0, TimeSpan.Zero);
        var points = MetricDefinitions.FillBuckets(from, 7, TimeInterval.Hour, new Dictionary<DateTimeOffset, double>());
        Assert.Equal(7, points.Count);
        Assert.Equal(from.AddHours(6), points[^1].Bucket);
    }

    [Theory]
    [InlineData("bold-idp-web", "Web upload")]
    [InlineData(BoldIdp.Application.EmailIntake.EmailIntakeConstants.SourceSystem, "Email")]
    [InlineData(BoldIdp.Application.EmailIntake.MediatorEmailDocumentIngestor.SourceSystem, "Email")]
    [InlineData(BoldIdp.Application.FolderIntake.MediatorFolderDocumentIngestor.SourceSystem, "Folder")]
    [InlineData("API", "API")]
    [InlineData("Mobile", "Mobile")]
    [InlineData(null, "Unknown")]
    [InlineData("  ", "Unknown")]
    [InlineData("SharePoint", "SharePoint")]
    public void Intake_Source_Labels(string? stored, string expected) =>
        Assert.Equal(expected, MetricDefinitions.SourceOf(stored));

    [Theory]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("+1", "'+1")]
    [InlineData("-5", "'-5")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Csv_Cells_Are_Escaped(string value, string expected) =>
        Assert.Equal(expected, MetricDefinitions.CsvCell(value));
}
