using BoldIdp.Application.Monitoring;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Monitoring.MonitoringSeed;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>
/// FEAT-0001 R1, R3, R5, R6, R8, R9, R10, R11.4: the Monitor and Analytics queries. The same cases run against the repository store
/// (<see cref="MonitoringQueryTests"/>) and against PostgreSQL (<see cref="DatabaseMonitoringQueryTests"/>), so both stores give the same answers.
/// </summary>
public abstract class MonitoringQueryCases
{
    protected static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 30, 0, TimeSpan.Zero);
    protected static readonly DateTimeOffset Today = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);

    private MonitoringSeed? _seedValue;
    private AnalyticsQueryHandlers? _analyticsValue;
    private MonitorQueryHandlers? _monitorValue;

    private MonitoringSeed _seed => _seedValue ?? throw new InvalidOperationException("Call Use() first.");
    private AnalyticsQueryHandlers _analytics => _analyticsValue!;
    private MonitorQueryHandlers _monitor => _monitorValue!;

    /// <summary>False when the store is not available (no test database): every case then returns without asserting.</summary>
    protected bool Ready => _seedValue is not null;

    protected void Use(MonitoringSeed seed, IMonitoringReadStore store, ISchemaPackageRepository packages)
    {
        var clock = new FixedClock(Now);
        _seedValue = seed;
        _analyticsValue = new AnalyticsQueryHandlers(store, clock);
        _monitorValue = new MonitorQueryHandlers(store, packages, clock, Options.Create(new MonitoringOptions()));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Summary_Counts_Today_Yesterday_Waiting_And_Estimate_For_The_Caller_Tenant_Only()
    {
        if (!Ready) return;
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-2), DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));
        await _seed.AddAsync(Document(TenantA, Today.AddHours(-3), DocumentStatus.Processing, ProcessingStage.OCRProcessing));
        await _seed.AddAsync(Document(TenantB, Now.AddHours(-1), DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));

        // One approved review this week that took 4 minutes, so the estimate is 2 waiting x 4 min.
        var done = await _seed.FinishedAsync(TenantA, Now.AddDays(-2), Now.AddDays(-2).AddMinutes(10));
        await _seed.ReviewAsync(done, Now.AddDays(-2).AddMinutes(6), Now.AddDays(-2).AddMinutes(10), approve: true, ["A"]);

        var summary = await _analytics.Handle(new GetAnalyticsSummaryQuery(TenantA, null), default);

        Assert.Equal(2, summary.DocumentsToday);
        Assert.Equal(1, summary.DocumentsYesterday);
        Assert.Equal(2, summary.WaitingForReview);
        Assert.Equal(8, summary.EstimatedReviewMinutes);
        Assert.Equal("7d", summary.Range);
    }

    [Fact]
    public async Task Summary_Estimate_Uses_Three_Minutes_Without_Review_History()
    {
        if (!Ready) return;
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));
        var summary = await _analytics.Handle(new GetAnalyticsSummaryQuery(TenantA, "7d"), default);
        Assert.Equal(3, summary.EstimatedReviewMinutes);
    }

    [Fact]
    public async Task Summary_Rates_Follow_The_Metric_Definitions()
    {
        if (!Ready) return;
        // STP: clean approve (yes), corrected approve (no), rejected (no), completed without review (yes) -> 50%.
        var clean = await _seed.FinishedAsync(TenantA, Now.AddDays(-1).AddHours(-1), Now.AddDays(-1));
        await _seed.ReviewAsync(clean, Now.AddDays(-1).AddMinutes(-5), Now.AddDays(-1), true, ["InvoiceNumber", "Total"]);
        var corrected = await _seed.FinishedAsync(TenantA, Now.AddDays(-1).AddHours(-1), Now.AddDays(-1), overridden: true);
        await _seed.ReviewAsync(corrected, Now.AddDays(-1).AddMinutes(-5), Now.AddDays(-1), true, ["InvoiceNumber", "Total"], "InvoiceNumber");
        var rejected = await _seed.FinishedAsync(TenantA, Now.AddDays(-1).AddHours(-1), Now.AddDays(-1), DocumentStatus.Rejected);
        await _seed.ReviewAsync(rejected, Now.AddDays(-1).AddMinutes(-5), Now.AddDays(-1), false, ["InvoiceNumber"]);
        await _seed.FinishedAsync(TenantA, Now.AddDays(-1).AddHours(-1), Now.AddDays(-1));

        var summary = await _analytics.Handle(new GetAnalyticsSummaryQuery(TenantA, "7d"), default);

        Assert.Equal(50.0, summary.StpRate);
        Assert.Null(summary.StpRatePrevious);
        Assert.Equal(66.7, summary.ClassifierAccuracy);          // 2 of 3 reviews kept the type
        Assert.Equal(75.0, summary.FieldAccuracy);               // 3 of 4 approved fields unchanged
        Assert.Equal(50.0, summary.DocumentsWithoutCorrections); // 1 of 2 approvals
        Assert.Equal(3600.0, summary.AverageTimeToCompleteSeconds); // completed documents only, 1 h each
    }

    [Fact]
    public async Task Summary_Rates_Are_Null_Without_Data_And_Bad_Range_Is_Rejected()
    {
        if (!Ready) return;
        var summary = await _analytics.Handle(new GetAnalyticsSummaryQuery(TenantA, "30d"), default);
        Assert.Null(summary.StpRate);
        Assert.Null(summary.ClassifierAccuracy);
        Assert.Null(summary.FieldAccuracy);
        Assert.Null(summary.DocumentsWithoutCorrections);
        Assert.Null(summary.AverageTimeToCompleteSeconds);

        var ex = await Assert.ThrowsAsync<MonitoringRequestException>(() => _analytics.Handle(new GetAnalyticsSummaryQuery(TenantA, "1y"), default));
        Assert.Contains("range", ex.Errors.Single());
    }

    [Fact]
    public async Task Documents_Timeseries_Has_Every_Day_With_Zero_For_Empty_Days()
    {
        if (!Ready) return;
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued));
        await _seed.AddAsync(Document(TenantA, Today.AddDays(-2).AddHours(5), DocumentStatus.Processing, ProcessingStage.Queued));
        await _seed.AddAsync(Document(TenantA, Today.AddDays(-9), DocumentStatus.Processing, ProcessingStage.Queued));
        await _seed.AddAsync(Document(TenantB, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued));

        var series = await _analytics.Handle(new GetTimeseriesQuery(TenantA, "documents", "7d", null), default);

        Assert.Equal(7, series.Points.Count);
        Assert.Equal(Today.AddDays(-6), series.Points[0].Bucket);
        Assert.Equal(Today, series.Points[^1].Bucket);
        Assert.Equal(new double[] { 0, 0, 0, 0, 1, 0, 1 }, series.Points.Select(p => p.Value));
        Assert.Equal("day", series.Interval);
    }

    [Fact]
    public async Task Run_Timeseries_Give_Hourly_Throughput_Queue_And_Duration_For_Six_Hours()
    {
        if (!Ready) return;
        var a = await _seed.AddAsync(Document(TenantA, Now.AddHours(-3), DocumentStatus.Completed, ProcessingStage.Approved));
        var b = await _seed.AddAsync(Document(TenantA, Now.AddHours(-3), DocumentStatus.Processing, ProcessingStage.OCRProcessing));
        await _seed.JobAsync(a, new DateTimeOffset(2026, 11, 26, 10, 10, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 26, 10, 12, 0, TimeSpan.Zero));
        await _seed.JobAsync(b, new DateTimeOffset(2026, 11, 26, 11, 50, 0, TimeSpan.Zero), null);

        var throughput = await _analytics.Handle(new GetTimeseriesQuery(TenantA, "throughput", "6h", null), default);
        var queue = await _analytics.Handle(new GetTimeseriesQuery(TenantA, "queue", "6h", "hour"), default);
        var duration = await _analytics.Handle(new GetTimeseriesQuery(TenantA, "duration", "6h", null), default);

        Assert.Equal(7, throughput.Points.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 6, 0, 0, TimeSpan.Zero), throughput.Points[0].Bucket);
        Assert.Equal(1, throughput.Points.Single(p => p.Bucket.Hour == 10).Value);
        Assert.Equal(1, queue.Points.Single(p => p.Bucket.Hour == 11).Value);   // b is open at 12:00
        Assert.Equal(0, queue.Points.Single(p => p.Bucket.Hour == 9).Value);
        Assert.Equal(120, duration.Points.Single(p => p.Bucket.Hour == 10).Value);
    }

    [Theory]
    [InlineData("cost", "7d", null, "metric")]
    [InlineData("documents", "1h", null, "range")]
    [InlineData("documents", "6h", "day", "interval")]
    [InlineData("documents", "7d", "minute", "interval")]
    public async Task Timeseries_Rejects_Unknown_Values(string metric, string range, string? interval, string expected)
    {
        if (!Ready) return;
        var ex = await Assert.ThrowsAsync<MonitoringRequestException>(() => _analytics.Handle(new GetTimeseriesQuery(TenantA, metric, range, interval), default));
        Assert.Contains(ex.Errors, e => e.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Corrections_Rank_Fields_By_Share_Of_Approved_Reviews()
    {
        if (!Ready) return;
        for (var i = 0; i < 4; i++)
        {
            var d = await _seed.FinishedAsync(TenantA, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(5));
            var corrected = i switch { 0 => new[] { "InvoiceNumber", "Tax" }, 1 => new[] { "InvoiceNumber" }, _ => Array.Empty<string>() };
            await _seed.ReviewAsync(d, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(5), true, ["InvoiceNumber", "Tax", "Vendor"], corrected);
        }

        var other = await _seed.FinishedAsync(TenantB, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(5));
        await _seed.ReviewAsync(other, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(5), true, ["Vendor"], "Vendor");

        var rows = await _analytics.Handle(new GetCorrectionsQuery(TenantA, "7d", 5), default);

        Assert.Collection(rows,
            r => { Assert.Equal("InvoiceNumber", r.FieldName); Assert.Equal("Invoice Number", r.DisplayName); Assert.Equal(2, r.CorrectedCount); Assert.Equal(4, r.ReviewCount); Assert.Equal(50.0, r.Share); },
            r => { Assert.Equal("Tax", r.FieldName); Assert.Equal(25.0, r.Share); });
    }

    [Fact]
    public async Task Sources_Group_Intake_Channels_And_Report_Unknown()
    {
        if (!Ready) return;
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued, source: "bold-idp-web"));
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued, source: "EmailInbox"));
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued, source: "Email"));
        await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued, source: null));
        await _seed.AddAsync(Document(TenantB, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.Queued, source: "Folder"));

        var rows = await _analytics.Handle(new GetSourcesQuery(TenantA, "7d"), default);

        Assert.Equal(new[] { ("Email", 2, (double?)50.0), ("Unknown", 1, 25.0), ("Web upload", 1, 25.0) }, rows.Select(r => (r.Source, r.Count, r.Share)));
    }

    [Fact]
    public async Task Pipeline_Counts_Each_Stage_In_Order()
    {
        if (!Ready) return;
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Uploaded, ProcessingStage.Registered));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Processing, ProcessingStage.OCRProcessing));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Processing, ProcessingStage.ClassificationProcessing));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Processing, ProcessingStage.ExtractionProcessing));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Processing, ProcessingStage.ValidationRequired));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));
        await _seed.AddAsync(Document(TenantA, Now, DocumentStatus.Completed, ProcessingStage.Approved));
        await _seed.AddAsync(Document(TenantB, Now, DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted));

        var stages = await _monitor.Handle(new GetPipelineQuery(TenantA), default);

        Assert.Equal(new[] { ("Ingest", 2), ("Classify", 1), ("Extract", 1), ("Validate", 1), ("Review", 1), ("Export", 0) }, stages.Select(s => (s.Stage, s.Count)));
    }

    [Fact]
    public async Task Overview_Has_A_Row_Per_Enabled_Schema_And_The_Classifier()
    {
        if (!Ready) return;
        var finished = await _seed.FinishedAsync(TenantA, Now.AddHours(-2), Now.AddMinutes(-30));
        await _seed.JobAsync(finished, Now.AddMinutes(-40), Now.AddMinutes(-30));

        var overview = await _monitor.Handle(new GetMonitorOverviewQuery(TenantA), default);

        Assert.Equal(Now, overview.GeneratedAt);
        var invoice = overview.Rows.Single(r => r.SchemaName == "Invoice Processing");
        Assert.Equal("Process", invoice.Kind);
        Assert.Equal(1, invoice.ThroughputPerHour);
        Assert.Equal(100.0, invoice.StpRate);
        Assert.Equal("Healthy", invoice.Health);
        var classifier = overview.Rows[^1];
        Assert.Equal("Classification", classifier.Kind);
        Assert.Null(classifier.StpRate);
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    public async Task Overview_Flags_A_Stuck_Schema_At_The_Threshold(int queued, bool stuck)
    {
        if (!Ready) return;
        for (var i = 0; i < queued; i++)
        {
            await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.ExtractionProcessing));
        }

        var row = (await _monitor.Handle(new GetMonitorOverviewQuery(TenantA), default)).Rows.Single(r => r.SchemaName == "Invoice Processing");

        Assert.Equal(queued, row.Queue);
        Assert.Equal(stuck ? "Stuck" : "Healthy", row.Health);
    }

    [Fact]
    public async Task Overview_Is_Healthy_When_Work_Finished_Inside_The_Window()
    {
        if (!Ready) return;
        for (var i = 0; i < 100; i++)
        {
            await _seed.AddAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.ExtractionProcessing));
        }

        var done = await _seed.FinishedAsync(TenantA, Now.AddHours(-1), Now.AddMinutes(-9));
        await _seed.JobAsync(done, Now.AddMinutes(-20), Now.AddMinutes(-9));
        var row = (await _monitor.Handle(new GetMonitorOverviewQuery(TenantA), default)).Rows.Single(r => r.SchemaName == "Invoice Processing");
        Assert.Equal("Healthy", row.Health);
    }

    private async Task<DocumentContext> FailedAsync(Guid tenant, string name, string action, string message, DateTimeOffset at)
    {
        var document = Document(tenant, at.AddMinutes(-1), DocumentStatus.Failed, ProcessingStage.Failed, name: name);
        document.AddAudit(action, metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = message }, occurredAtUtc: at);
        return await _seed.AddAsync(document);
    }

    [Fact]
    public async Task Error_Log_Lists_Errors_And_Warnings_Newest_First_With_Filters()
    {
        if (!Ready) return;
        var ocr = await FailedAsync(TenantA, "scan.pdf", HistoryEventTypes.OcrFailed, "Engine unavailable", Now.AddHours(-1));
        await FailedAsync(TenantA, "empty.pdf", HistoryEventTypes.ExtractionEmpty, "No fields", Now.AddMinutes(-10));
        await FailedAsync(TenantB, "other.pdf", HistoryEventTypes.OcrFailed, "Other tenant", Now.AddMinutes(-5));

        var all = (await _monitor.Handle(new GetErrorLogQuery(TenantA, null, null, null, null, null), default)).Page;
        Assert.Equal(2, all.Total);
        Assert.Equal("Warning", all.Items[0].Event);
        Assert.Equal("Extract", all.Items[0].Step);
        Assert.Equal("Error", all.Items[1].Event);
        Assert.Equal("OCR", all.Items[1].Step);
        Assert.Equal("OCR Failed: Engine unavailable", all.Items[1].Description);

        var errors = (await _monitor.Handle(new GetErrorLogQuery(TenantA, null, "error", null, null, null), default)).Page;
        Assert.Equal(ocr.Id, errors.Items.Single().TransactionId);
        var byId = (await _monitor.Handle(new GetErrorLogQuery(TenantA, ocr.Id.ToString()[..8], null, null, null, null), default)).Page;
        Assert.Equal(ocr.Id, byId.Items.Single().TransactionId);
        var byText = (await _monitor.Handle(new GetErrorLogQuery(TenantA, "no fields", null, null, null, null), default)).Page;
        Assert.Single(byText.Items);
        var older = (await _monitor.Handle(new GetErrorLogQuery(TenantA, null, null, null, Now.AddHours(-2), Now.AddMinutes(-30)), default)).Page;
        Assert.Equal(ocr.Id, older.Items.Single().TransactionId);
    }

    [Fact]
    public async Task Error_Log_Csv_Escapes_Formulas()
    {
        if (!Ready) return;
        await FailedAsync(TenantA, "=HYPERLINK(\"x\").pdf", HistoryEventTypes.OcrFailed, "boom", Now.AddMinutes(-1));
        var result = await _monitor.Handle(new GetErrorLogQuery(TenantA, null, null, null, null, null, Csv: true), default);
        Assert.False(result.Truncated);
        var line = result.Csv!.Split("\r\n")[1];
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\").pdf\"", line);
    }

    [Fact]
    public async Task Error_Log_Csv_Keeps_The_Newest_Ten_Thousand_Rows()
    {
        if (!Ready) return;
        var document = Document(TenantA, Now.AddHours(-2), DocumentStatus.Failed, ProcessingStage.Failed);
        for (var i = 0; i < MonitorQueryHandlers.CsvRowLimit + 1; i++)
        {
            document.AddAudit(HistoryEventTypes.OcrFailed, metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = "n" + i }, occurredAtUtc: Now.AddHours(-1).AddSeconds(i * 0.1));
        }

        await _seed.AddAsync(document);
        var result = await _monitor.Handle(new GetErrorLogQuery(TenantA, null, null, null, null, null, Csv: true), default);

        Assert.True(result.Truncated);
        var lines = result.Csv!.TrimEnd().Split("\r\n");
        Assert.Equal(MonitorQueryHandlers.CsvRowLimit + 1, lines.Length);
        Assert.Contains("n10000", lines[1]);
        Assert.DoesNotContain(lines, l => l.EndsWith(",OCR Failed: n0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Error_Log_Rejects_Bad_Level_Dates_And_Paging()
    {
        if (!Ready) return;
        var ex = await Assert.ThrowsAsync<MonitoringRequestException>(() =>
            _monitor.Handle(new GetErrorLogQuery(TenantA, null, "fatal", null, Now, Now.AddHours(-1), 0, 500), default));
        Assert.Equal(3, ex.Errors.Count);
    }
}

public sealed class MonitoringQueryTests : MonitoringQueryCases
{
    public MonitoringQueryTests()
    {
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var reviews = new InMemoryReviewRepository();
        var jobs = new InMemoryProcessingJobRepository();
        Use(new MonitoringSeed(documents, reviews, jobs),
            new RepositoryMonitoringReadStore(documents, reviews, jobs, new InMemoryExportJobRepository()),
            new InMemorySchemaPackageRepository(new SystemSchemaPackageLibrary()));
    }
}
