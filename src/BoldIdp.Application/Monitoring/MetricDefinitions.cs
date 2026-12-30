using System.Globalization;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;

namespace BoldIdp.Application.Monitoring;

/// <summary>The stages shown on Home and Monitor.</summary>
public enum PipelineStage
{
    Ingest = 0,
    Classify = 1,
    Extract = 2,
    Validate = 3,
    Review = 4,
    Export = 5,
    OCR = 6
}

public enum MonitorHealth
{
    Healthy = 0,
    Stuck = 1
}

public enum TimeInterval
{
    Hour = 0,
    Day = 1
}

/// <summary>Per-deployment Monitor settings (<c>Monitoring</c> section).</summary>
public sealed class MonitoringOptions
{
    public const string SectionName = "Monitoring";

    /// <summary>A schema queue at or above this size with nothing finished in the window is "Stuck".</summary>
    public int StuckQueueThreshold { get; set; } = 100;

    public int StuckWindowMinutes { get; set; } = 10;
}

/// <summary>A finished document (Completed or Rejected) and what its review did.</summary>
public sealed record FinishedDocument(DocumentStatus Status, bool HasReview, bool ReviewApproved, bool ReviewCorrected);

/// <summary>A decided review: whether it was approved, the document type was overridden, and how many fields were reviewed and corrected.</summary>
public sealed record ReviewedDocument(bool Approved, bool TypeOverridden, int ReviewedFields, int CorrectedFields, bool Classified = true);

public enum SchemaHealthLabel
{
    InsufficientData = 0,
    Healthy = 1,
    NeedsAttention = 2,
    Unhealthy = 3
}

public sealed record TimePoint(DateTimeOffset Bucket, double Value);

/// <summary>
/// Every Home, Monitor and Analytics formula in one place (ST-011). Rates are 0-100 with one decimal, or null when there is no data.
/// </summary>
public static class MetricDefinitions
{
    /// <summary>Minutes per waiting document when there is no review history.</summary>
    public const double DefaultReviewMinutes = 3;

    public static double? Rate(int part, int total) =>
        total <= 0 ? null : Math.Round(part * 100.0 / total, 1, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Interim STP while V1 reviews every document: Completed with no review, or with an approved review that corrected nothing,
    /// over all finished (Completed or Rejected) documents.
    /// </summary>
    public static double? StraightThroughRate(IReadOnlyCollection<FinishedDocument> finished) =>
        Rate(finished.Count(IsStraightThrough), finished.Count);

    public static bool IsStraightThrough(FinishedDocument d) =>
        d.Status == DocumentStatus.Completed && (!d.HasReview || (d.ReviewApproved && !d.ReviewCorrected));

    public static double? ClassifierAccuracy(IReadOnlyCollection<ReviewedDocument> reviews) =>
        Rate(reviews.Count(r => r.Classified && !r.TypeOverridden), reviews.Count);

    public static double? FieldAccuracy(IReadOnlyCollection<ReviewedDocument> reviews)
    {
        var approved = reviews.Where(r => r.Approved).ToArray();
        var fields = approved.Sum(r => r.ReviewedFields);
        return Rate(fields - approved.Sum(r => Math.Min(r.CorrectedFields, r.ReviewedFields)), fields);
    }

    public const double HealthyAccuracy = 80;
    public const double NeedsAttentionAccuracy = 50;
    public const int MinReviewedDocuments = 5;

    /// <summary>Field accuracy of a schema package from its approved reviews. A field empty before and after review has nothing to extract and is left out; a filled-in missing field counts as incorrect.</summary>
    public static double? SchemaAccuracy(IReadOnlyCollection<DecidedReviewRow> reviews)
    {
        var fields = reviews.Where(r => r.Approved).SelectMany(r => r.Fields).Where(f => !f.Empty).ToArray();
        return Rate(fields.Count(f => !f.Corrected), fields.Length);
    }

    public static SchemaHealthLabel SchemaHealth(double? accuracy, int reviewedDocuments)
    {
        if (reviewedDocuments < MinReviewedDocuments || accuracy is null) return SchemaHealthLabel.InsufficientData;
        return accuracy >= HealthyAccuracy ? SchemaHealthLabel.Healthy
            : accuracy >= NeedsAttentionAccuracy ? SchemaHealthLabel.NeedsAttention
            : SchemaHealthLabel.Unhealthy;
    }

    public static double? DocumentsWithoutCorrections(IReadOnlyCollection<ReviewedDocument> reviews)
    {
        var approved = reviews.Where(r => r.Approved).ToArray();
        return Rate(approved.Count(r => r.CorrectedFields == 0), approved.Length);
    }

    /// <summary>The live stage of a document, or null when it is finished, failed or archived (Export is counted from export jobs).</summary>
    public static PipelineStage? StageOf(DocumentStatus status, ProcessingStage stage)
    {
        switch (status)
        {
            case DocumentStatus.ReviewRequired:
                return PipelineStage.Review;
            case DocumentStatus.Uploaded:
                return PipelineStage.Ingest;
            case DocumentStatus.Processing:
                return stage switch
                {
                    ProcessingStage.ClassificationProcessing or ProcessingStage.ClassificationCompleted => PipelineStage.Classify,
                    ProcessingStage.ExtractionProcessing or ProcessingStage.ExtractionCompleted => PipelineStage.Extract,
                    ProcessingStage.OCRProcessing or ProcessingStage.OCRCompleted => PipelineStage.OCR,
                    ProcessingStage.ValidationRequired => PipelineStage.Validate,
                    _ => PipelineStage.Ingest
                };
            default:
                return null;
        }
    }

    /// <summary>
    /// The Export stage of the Monitor Transactions filter (ST-011): a document with at least one successfully exported job.
    /// Documents with only pending, queued, exporting or failed jobs, or no job, are not in Export.
    /// </summary>
    public static bool IsInExport(IReadOnlyCollection<ExportStatus> exportJobs) =>
        exportJobs.Contains(ExportStatus.Exported);

    /// <summary>Queue = received or processing, not yet in review or finished.</summary>
    public static bool IsQueued(PipelineStage stage) => stage == PipelineStage.OCR || stage <= PipelineStage.Validate;

    public static DateTimeOffset StuckWindowStart(DateTimeOffset now, MonitoringOptions options) =>
        now.AddMinutes(-Math.Max(options.StuckWindowMinutes, 1));

    public static MonitorHealth Health(int queue, int finishedInWindow, MonitoringOptions options) =>
        queue >= options.StuckQueueThreshold && finishedInWindow == 0 ? MonitorHealth.Stuck : MonitorHealth.Healthy;

    public static int EstimatedReviewMinutes(int waiting, IReadOnlyCollection<TimeSpan> recentReviewDurations)
    {
        if (waiting <= 0) return 0;
        var perDocument = recentReviewDurations.Count == 0 ? DefaultReviewMinutes : Median(recentReviewDurations).TotalMinutes;
        return (int)Math.Ceiling(waiting * perDocument);
    }

    public static TimeSpan Median(IReadOnlyCollection<TimeSpan> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : TimeSpan.FromTicks((sorted[mid - 1].Ticks + sorted[mid].Ticks) / 2);
    }

    public static DateTimeOffset BucketOf(DateTimeOffset at, TimeInterval interval)
    {
        var utc = at.ToUniversalTime();
        return interval == TimeInterval.Day
            ? new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
            : new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    public static IReadOnlyList<TimePoint> FillBuckets(DateTimeOffset from, int count, TimeInterval interval, IReadOnlyDictionary<DateTimeOffset, double> values)
    {
        var points = new List<TimePoint>(count);
        for (var i = 0; i < count; i++)
        {
            var bucket = interval == TimeInterval.Day ? from.AddDays(i) : from.AddHours(i);
            points.Add(new TimePoint(bucket, values.TryGetValue(bucket, out var v) ? v : 0));
        }

        return points;
    }

    /// <summary>
    /// Intake channel label from the stored <c>source_system</c>: the web client sends "bold-idp-web", email intake "EmailInbox" or "Email",
    /// watched folders "Folder". Rows written without a source (older rows) report "Unknown".
    /// </summary>
    public static string SourceOf(string? sourceSystem)
    {
        var value = sourceSystem?.Trim() ?? string.Empty;
        if (value.Length == 0) return "Unknown";
        if (value.Contains("web", StringComparison.OrdinalIgnoreCase) || value.Equals("Upload", StringComparison.OrdinalIgnoreCase)) return "Web upload";
        if (value.Contains("mail", StringComparison.OrdinalIgnoreCase)) return "Email";
        if (value.Contains("folder", StringComparison.OrdinalIgnoreCase)) return "Folder";
        if (value.Contains("mobile", StringComparison.OrdinalIgnoreCase)) return "Mobile";
        if (value.Equals("api", StringComparison.OrdinalIgnoreCase)) return "API";
        return value;
    }

    /// <summary>One CSV cell: formula prefixes (= + - @) are neutralised and the cell is quoted when needed.</summary>
    public static string CsvCell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@')
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    public static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
