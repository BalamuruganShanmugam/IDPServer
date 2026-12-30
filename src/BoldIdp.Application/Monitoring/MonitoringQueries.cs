using System.Text;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Contracts.Monitoring;
using BoldIdp.Domain;
using MediatR;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Monitoring;

/// <summary>Invalid query values (range, metric, interval, dates, paging). Every problem is listed; the API answers 422.</summary>
public sealed class MonitoringRequestException(IReadOnlyList<string> errors) : Exception(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>A period made of whole buckets ending with the bucket that holds "now".</summary>
public sealed record MonitoringPeriod(DateTimeOffset From, DateTimeOffset To, int Buckets, TimeInterval Interval)
{
    public MonitoringPeriod Previous => this with { From = From - (To - From), To = From };

    public static MonitoringPeriod Ending(DateTimeOffset now, int buckets, TimeInterval interval)
    {
        var current = MetricDefinitions.BucketOf(now, interval);
        var step = interval == TimeInterval.Day ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);
        return new MonitoringPeriod(current - (step * (buckets - 1)), current + step, buckets, interval);
    }
}

public static class MonitoringRanges
{
    /// <summary>Parses <c>6h</c>, <c>7d</c> (default) or <c>30d</c>, and <c>hour</c> or <c>day</c> (default: hour for 6h, otherwise day).</summary>
    public static MonitoringPeriod Parse(string? range, string? interval, DateTimeOffset now, ICollection<string> errors, bool allowHours = true)
    {
        var r = string.IsNullOrWhiteSpace(range) ? "7d" : range.Trim().ToLowerInvariant();
        TimeSpan length;
        switch (r)
        {
            case "6h" when allowHours: length = TimeSpan.FromHours(6); break;
            case "7d": length = TimeSpan.FromDays(7); break;
            case "30d": length = TimeSpan.FromDays(30); break;
            default:
                errors.Add($"range '{range}' is not supported. Use {(allowHours ? "6h, " : string.Empty)}7d or 30d.");
                return MonitoringPeriod.Ending(now, 7, TimeInterval.Day);
        }

        TimeInterval step;
        switch (string.IsNullOrWhiteSpace(interval) ? (r == "6h" ? "hour" : "day") : interval.Trim().ToLowerInvariant())
        {
            case "hour": step = TimeInterval.Hour; break;
            case "day" when r != "6h": step = TimeInterval.Day; break;
            default:
                errors.Add($"interval '{interval}' is not supported for range {r}. Use hour{(r == "6h" ? string.Empty : " or day")}.");
                return MonitoringPeriod.Ending(now, 7, TimeInterval.Day);
        }

        // 6h is seven hourly points (-6h .. now); days are whole calendar days including today (UTC).
        var buckets = step == TimeInterval.Hour ? (int)length.TotalHours + (r == "6h" ? 1 : 0) : (int)length.TotalDays;
        return MonitoringPeriod.Ending(now, buckets, step);
    }

    public static void ThrowIfAny(List<string> errors)
    {
        if (errors.Count > 0) throw new MonitoringRequestException(errors);
    }
}

// ---------------------------------------------------------------- Analytics

public sealed record GetAnalyticsSummaryQuery(Guid TenantId, string? Range) : IRequest<AnalyticsSummaryDto>;

public sealed record GetTimeseriesQuery(Guid TenantId, string? Metric, string? Range, string? Interval) : IRequest<TimeseriesDto>;

public sealed record GetCorrectionsQuery(Guid TenantId, string? Range, int? Top) : IRequest<IReadOnlyList<FieldCorrectionDto>>;

public sealed record GetSourcesQuery(Guid TenantId, string? Range) : IRequest<IReadOnlyList<SourceShareDto>>;

public sealed class AnalyticsQueryHandlers :
    IRequestHandler<GetAnalyticsSummaryQuery, AnalyticsSummaryDto>,
    IRequestHandler<GetTimeseriesQuery, TimeseriesDto>,
    IRequestHandler<GetCorrectionsQuery, IReadOnlyList<FieldCorrectionDto>>,
    IRequestHandler<GetSourcesQuery, IReadOnlyList<SourceShareDto>>
{
    public static readonly string[] Metrics = ["documents", "stp", "throughput", "queue", "duration"];

    private readonly IMonitoringReadStore _store;
    private readonly TimeProvider _time;

    public AnalyticsQueryHandlers(IMonitoringReadStore store, TimeProvider time, BoldIdp.Application.Identity.ICallerPrincipalAccessor? caller = null, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _store = caller is null || scope is null ? store : new ScopedMonitoringReadStore(store, caller, scope);
        _time = time;
    }

    public async Task<AnalyticsSummaryDto> Handle(GetAnalyticsSummaryQuery request, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var errors = new List<string>();
        var period = MonitoringRanges.Parse(request.Range, "day", now, errors, allowHours: false);
        MonitoringRanges.ThrowIfAny(errors);
        var previous = period.Previous;
        var today = MonitoringPeriod.Ending(now, 1, TimeInterval.Day);

        var received = await _store.CountReceivedAsync(request.TenantId, today.Previous.From, today.To, TimeInterval.Day, cancellationToken: cancellationToken);
        var finished = await _store.GetFinishedAsync(request.TenantId, previous.From, period.To, cancellationToken);
        var reviews = await _store.GetDecidedReviewsAsync(request.TenantId, Min(previous.From, now.AddDays(-7)), period.To, cancellationToken);
        var live = await _store.CountLiveDocumentsAsync(request.TenantId, cancellationToken);

        var waiting = live.Where(x => x.Status == DocumentStatus.ReviewRequired).Sum(x => x.Count);
        var recentDurations = reviews
            .Where(r => r.Approved && r.StartedAt is not null && r.DecidedAt >= now.AddDays(-7) && r.DecidedAt >= r.StartedAt)
            .Select(r => r.DecidedAt - r.StartedAt!.Value)
            .ToArray();
        var inPeriod = reviews.Where(r => In(r.DecidedAt, period)).Select(ToReviewed).ToArray();

        return new AnalyticsSummaryDto
        {
            Range = period.Buckets == 30 ? "30d" : "7d",
            DocumentsToday = received.GetValueOrDefault(today.From),
            DocumentsYesterday = received.GetValueOrDefault(today.Previous.From),
            StpRate = Stp(finished.Where(f => In(f.FinishedAt, period)), reviews),
            StpRatePrevious = Stp(finished.Where(f => In(f.FinishedAt, previous)), reviews),
            WaitingForReview = waiting,
            EstimatedReviewMinutes = MetricDefinitions.EstimatedReviewMinutes(waiting, recentDurations),
            AverageTimeToCompleteSeconds = AverageCompleteSeconds(finished.Where(f => In(f.FinishedAt, period))),
            AverageTimeToCompleteSecondsPrevious = AverageCompleteSeconds(finished.Where(f => In(f.FinishedAt, previous))),
            ClassifierAccuracy = MetricDefinitions.ClassifierAccuracy(inPeriod),
            FieldAccuracy = MetricDefinitions.FieldAccuracy(inPeriod),
            DocumentsWithoutCorrections = MetricDefinitions.DocumentsWithoutCorrections(inPeriod),
            GeneratedAt = now
        };
    }

    public async Task<TimeseriesDto> Handle(GetTimeseriesQuery request, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var errors = new List<string>();
        var metric = string.IsNullOrWhiteSpace(request.Metric) ? "documents" : request.Metric.Trim().ToLowerInvariant();
        if (!Metrics.Contains(metric))
        {
            errors.Add($"metric '{request.Metric}' is not supported. Use {string.Join(", ", Metrics)}.");
        }

        var period = MonitoringRanges.Parse(request.Range, request.Interval, now, errors);
        MonitoringRanges.ThrowIfAny(errors);

        IReadOnlyDictionary<DateTimeOffset, double> values = metric switch
        {
            "documents" => (await _store.CountReceivedAsync(request.TenantId, period.From, period.To, period.Interval, cancellationToken: cancellationToken)).ToDictionary(x => x.Key, x => (double)x.Value),
            "stp" => await StpSeriesAsync(request.TenantId, period, cancellationToken),
            _ => RunSeries(metric, await _store.GetProcessingRunsAsync(request.TenantId, period.From, period.To, cancellationToken), period, now)
        };

        return new TimeseriesDto
        {
            Metric = metric,
            Range = request.Range?.Trim().ToLowerInvariant() ?? "7d",
            Interval = period.Interval == TimeInterval.Hour ? "hour" : "day",
            Points = MetricDefinitions.FillBuckets(period.From, period.Buckets, period.Interval, values).Select(p => new TimePointDto(p.Bucket, p.Value)).ToArray()
        };
    }

    public async Task<IReadOnlyList<FieldCorrectionDto>> Handle(GetCorrectionsQuery request, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var period = MonitoringRanges.Parse(request.Range, "day", _time.GetUtcNow(), errors, allowHours: false);
        var top = request.Top ?? 5;
        if (top is < 1 or > 20) errors.Add("top must be between 1 and 20.");
        MonitoringRanges.ThrowIfAny(errors);

        var approved = (await _store.GetDecidedReviewsAsync(request.TenantId, period.From, period.To, cancellationToken)).Where(r => r.Approved).ToArray();
        return approved
            .SelectMany(r => r.Fields.GroupBy(f => f.FieldName, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, Corrected: g.Any(f => f.Corrected))))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FieldCorrectionDto(g.Key, DisplayName(g.Key), g.Count(x => x.Corrected), g.Count(), MetricDefinitions.Rate(g.Count(x => x.Corrected), g.Count())))
            .Where(x => x.CorrectedCount > 0)
            .OrderByDescending(x => x.CorrectedCount).ThenBy(x => x.FieldName, StringComparer.Ordinal)
            .Take(top)
            .ToArray();
    }

    public async Task<IReadOnlyList<SourceShareDto>> Handle(GetSourcesQuery request, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var period = MonitoringRanges.Parse(request.Range, "day", _time.GetUtcNow(), errors, allowHours: false);
        MonitoringRanges.ThrowIfAny(errors);

        var counts = (await _store.CountSourcesAsync(request.TenantId, period.From, period.To, cancellationToken: cancellationToken))
            .GroupBy(x => MetricDefinitions.SourceOf(x.Key))
            .Select(g => (Source: g.Key, Count: g.Sum(x => x.Value)))
            .ToArray();
        var total = counts.Sum(x => x.Count);
        return counts.OrderByDescending(x => x.Count).ThenBy(x => x.Source, StringComparer.Ordinal)
            .Select(x => new SourceShareDto(x.Source, x.Count, MetricDefinitions.Rate(x.Count, total)))
            .ToArray();
    }

    private async Task<IReadOnlyDictionary<DateTimeOffset, double>> StpSeriesAsync(Guid tenantId, MonitoringPeriod period, CancellationToken ct)
    {
        var finished = await _store.GetFinishedAsync(tenantId, period.From, period.To, ct);
        var reviews = await _store.GetDecidedReviewsAsync(tenantId, period.From, period.To, ct);
        return finished.GroupBy(f => MetricDefinitions.BucketOf(f.FinishedAt, period.Interval))
            .ToDictionary(g => g.Key, g => Stp(g, reviews) ?? 0d);
    }

    /// <summary>Throughput = runs finished in the bucket; queue = runs open at the bucket's end (or now); duration = average seconds of runs finished in the bucket.</summary>
    public static IReadOnlyDictionary<DateTimeOffset, double> RunSeries(string metric, IReadOnlyList<ProcessingRunRow> runs, MonitoringPeriod period, DateTimeOffset now)
    {
        var result = new Dictionary<DateTimeOffset, double>();
        var step = period.Interval == TimeInterval.Day ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);
        for (var i = 0; i < period.Buckets; i++)
        {
            var start = period.From + (step * i);
            var end = start + step;
            var finished = runs.Where(r => r.FinishedAt is { } f && f >= start && f < end).ToArray();
            var at = end < now ? end : now;
            result[start] = metric switch
            {
                "throughput" => finished.Length,
                "queue" => runs.Count(r => r.CreatedAt <= at && (r.FinishedAt is null || r.FinishedAt > at)),
                _ => finished.Length == 0 ? 0 : Math.Round(finished.Average(r => (r.FinishedAt!.Value - r.CreatedAt).TotalSeconds), 1)
            };
        }

        return result;
    }

    public static double? Stp(IEnumerable<FinishedDocumentRow> finished, IReadOnlyList<DecidedReviewRow> reviews)
    {
        var latest = reviews.GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.DecidedAt).First());
        return MetricDefinitions.StraightThroughRate(finished.Select(f =>
        {
            var hasReview = latest.TryGetValue(f.DocumentId, out var review);
            var status = f.Status == DocumentStatus.Ready ? DocumentStatus.Completed : f.Status;
            return new FinishedDocument(status, hasReview, review?.Approved ?? false, review?.Fields.Any(x => x.Corrected) ?? false);
        }).ToArray());
    }

    public static ReviewedDocument ToReviewed(DecidedReviewRow r) => new(r.Approved, r.TypeOverridden, r.Fields.Count, r.Fields.Count(f => f.Corrected), r.Classified);

    private static double? AverageCompleteSeconds(IEnumerable<FinishedDocumentRow> rows)
    {
        var done = rows.Where(r => r.Status != DocumentStatus.Rejected && r.FinishedAt >= r.CreatedAt).ToArray();
        return done.Length == 0 ? null : Math.Round(done.Average(r => (r.FinishedAt - r.CreatedAt).TotalSeconds), 1);
    }

    private static bool In(DateTimeOffset at, MonitoringPeriod period) => at >= period.From && at < period.To;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    /// <summary>"InvoiceNumber" / "invoice_number" -> "Invoice Number".</summary>
    public static string DisplayName(string fieldName)
    {
        var text = new StringBuilder();
        for (var i = 0; i < fieldName.Length; i++)
        {
            var c = fieldName[i];
            if (c is '_' or '-' or '.')
            {
                text.Append(' ');
                continue;
            }

            if (i > 0 && char.IsUpper(c) && char.IsLower(fieldName[i - 1]))
            {
                text.Append(' ');
            }

            text.Append(text.Length == 0 || text[^1] == ' ' ? char.ToUpperInvariant(c) : c);
        }

        return string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

// ---------------------------------------------------------------- Monitor

public sealed record GetPipelineQuery(Guid TenantId) : IRequest<IReadOnlyList<PipelineStageCountDto>>;

public sealed record GetMonitorOverviewQuery(Guid TenantId) : IRequest<MonitorOverviewDto>;

public sealed record GetSchemaHealthQuery(Guid TenantId) : IRequest<IReadOnlyList<SchemaHealthDto>>;

public sealed record GetErrorLogQuery(
    Guid TenantId,
    string? Search,
    string? Level,
    string? Schema,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Page = 1,
    int PageSize = 25,
    bool Csv = false) : IRequest<ErrorLogResult>;

public sealed record ErrorLogResult(ErrorLogPageDto Page, string? Csv, bool Truncated);

public sealed class MonitorQueryHandlers :
    IRequestHandler<GetPipelineQuery, IReadOnlyList<PipelineStageCountDto>>,
    IRequestHandler<GetMonitorOverviewQuery, MonitorOverviewDto>,
    IRequestHandler<GetSchemaHealthQuery, IReadOnlyList<SchemaHealthDto>>,
    IRequestHandler<GetErrorLogQuery, ErrorLogResult>
{
    public const int CsvRowLimit = 10_000;
    public const string ClassifierRowName = "Document type classifier";

    /// <summary>History actions shown in the error log: errors, and the softer outcomes as warnings.</summary>
    public static readonly IReadOnlyDictionary<string, string> ErrorActions = HistoryEventTypes.Catalogue
        .Where(x => x.Value.Category == HistoryCategories.Error)
        .ToDictionary(x => x.Key, x => x.Key is HistoryEventTypes.ExtractionFallbackUsed or HistoryEventTypes.ExtractionEmpty or HistoryEventTypes.ValidationFailed ? "Warning" : "Error", StringComparer.Ordinal);

    private readonly IMonitoringReadStore _store;
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _time;
    private readonly MonitoringOptions _options;

    public MonitorQueryHandlers(IMonitoringReadStore store, ISchemaPackageRepository packages, TimeProvider time, IOptions<MonitoringOptions> options, BoldIdp.Application.Identity.ICallerPrincipalAccessor? caller = null, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _store = caller is null || scope is null ? store : new ScopedMonitoringReadStore(store, caller, scope);
        _packages = packages;
        _time = time;
        _options = options.Value;
    }

    public async Task<IReadOnlyList<PipelineStageCountDto>> Handle(GetPipelineQuery request, CancellationToken cancellationToken)
    {
        var live = await _store.CountLiveDocumentsAsync(request.TenantId, cancellationToken);
        var counts = Enum.GetValues<PipelineStage>().ToDictionary(s => s, _ => 0);
        foreach (var row in live)
        {
            if (MetricDefinitions.StageOf(row.Status, row.Stage) is { } stage) counts[stage] += row.Count;
        }

        counts[PipelineStage.Export] = await _store.CountPendingExportsAsync(request.TenantId, cancellationToken: cancellationToken);
        return counts.OrderBy(x => x.Key == PipelineStage.OCR ? 1 : 2 * (int)x.Key).Select(x => new PipelineStageCountDto(x.Key.ToString(), x.Value)).ToArray();
    }

    public async Task<MonitorOverviewDto> Handle(GetMonitorOverviewQuery request, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var week = MonitoringPeriod.Ending(now, 7, TimeInterval.Day);
        var windowStart = MetricDefinitions.StuckWindowStart(now, _options);
        var hourStart = now.AddHours(-1);

        var live = await _store.CountLiveDocumentsAsync(request.TenantId, cancellationToken);
        var runs = await _store.GetProcessingRunsAsync(request.TenantId, windowStart < hourStart ? windowStart : hourStart, now.AddTicks(1), cancellationToken);
        var finished = await _store.GetFinishedAsync(request.TenantId, week.From, week.To, cancellationToken);
        var reviews = await _store.GetDecidedReviewsAsync(request.TenantId, week.From, week.To, cancellationToken);
        var schemas = (await _packages.ListAsync(false, cancellationToken)).Where(p => p.Package.Enabled).Select(p => p.Package.SchemaName)
            .Where(name => _store is not ScopedMonitoringReadStore scoped || scoped.Covers(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

        static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        int Queue(Func<LiveDocumentCount, bool> match) =>
            live.Where(x => match(x) && MetricDefinitions.StageOf(x.Status, x.Stage) is { } s && MetricDefinitions.IsQueued(s)).Sum(x => x.Count);

        var rows = schemas.Select(schema =>
        {
            var queue = Queue(x => Same(x.SchemaName, schema));
            var schemaRuns = runs.Where(r => Same(r.SchemaName, schema)).ToArray();
            return new MonitorSchemaRowDto
            {
                SchemaName = schema,
                Kind = "Process",
                Queue = queue,
                ThroughputPerHour = schemaRuns.Count(r => r.FinishedAt >= hourStart),
                StpRate = AnalyticsQueryHandlers.Stp(finished.Where(f => Same(f.SchemaName, schema)), reviews),
                Accuracy = MetricDefinitions.FieldAccuracy(reviews.Where(r => Same(r.SchemaName, schema)).Select(AnalyticsQueryHandlers.ToReviewed).ToArray()),
                Health = MetricDefinitions.Health(queue, schemaRuns.Count(r => r.FinishedAt >= windowStart), _options).ToString()
            };
        }).ToList();

        // The classifier sees every document before a schema is known: its queue is the documents not yet classified.
        var classifierQueue = Queue(x => MetricDefinitions.StageOf(x.Status, x.Stage) is PipelineStage.Ingest or PipelineStage.OCR or PipelineStage.Classify);
        rows.Add(new MonitorSchemaRowDto
        {
            SchemaName = ClassifierRowName,
            Kind = "Classification",
            Queue = classifierQueue,
            ThroughputPerHour = runs.Count(r => r.FinishedAt >= hourStart),
            StpRate = null,
            Accuracy = MetricDefinitions.ClassifierAccuracy(reviews.Select(AnalyticsQueryHandlers.ToReviewed).ToArray()),
            Health = MetricDefinitions.Health(classifierQueue, runs.Count(r => r.FinishedAt >= windowStart), _options).ToString()
        });

        return new MonitorOverviewDto { Rows = rows, GeneratedAt = now };
    }

    /// <summary>Extraction accuracy and health label per schema package, from every approved review of the tenant (no time range).</summary>
    public async Task<IReadOnlyList<SchemaHealthDto>> Handle(GetSchemaHealthQuery request, CancellationToken cancellationToken)
    {
        var reviews = await _store.GetDecidedReviewsAsync(request.TenantId, DateTimeOffset.UnixEpoch, _time.GetUtcNow().AddTicks(1), cancellationToken);
        var latest = reviews.Where(r => r.Approved).GroupBy(r => r.DocumentId).Select(g => g.OrderByDescending(r => r.DecidedAt).First()).ToArray();
        return (await _packages.ListAsync(false, cancellationToken))
            .Select(p => p.Package)
            .Where(p => _store is not ScopedMonitoringReadStore scoped || scoped.Covers(p.SchemaName))
            .OrderBy(p => p.SchemaName, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                var own = latest.Where(r => string.Equals(r.SchemaName, p.SchemaName, StringComparison.OrdinalIgnoreCase)).ToArray();
                var accuracy = MetricDefinitions.SchemaAccuracy(own);
                return new SchemaHealthDto
                {
                    SchemaPackageId = p.Metadata.PackageId.Value,
                    SchemaName = p.SchemaName,
                    DocumentType = p.DocumentType,
                    Source = p.SchemaSource == BoldIdp.Domain.SchemaPackages.SchemaSource.System ? "Prebuilt" : "Custom",
                    Accuracy = accuracy,
                    ReviewedDocuments = own.Length,
                    Label = MetricDefinitions.SchemaHealth(accuracy, own.Length).ToString()
                };
            }).ToArray();
    }

    public async Task<ErrorLogResult> Handle(GetErrorLogQuery request, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var errors = new List<string>();
        var from = request.From ?? now.AddDays(-7);
        var to = request.To ?? now.AddTicks(1);
        if (from > to) errors.Add("from must be earlier than to.");
        var level = string.IsNullOrWhiteSpace(request.Level) ? null : request.Level.Trim();
        if (level is not null && !level.Equals("Error", StringComparison.OrdinalIgnoreCase) && !level.Equals("Warning", StringComparison.OrdinalIgnoreCase))
            errors.Add($"level '{request.Level}' is not supported. Use Error or Warning.");
        if (!request.Csv && (request.Page < 1 || request.PageSize is < 1 or > 200))
            errors.Add("page must be 1 or more and pageSize between 1 and 200.");
        MonitoringRanges.ThrowIfAny(errors);

        var search = request.Search?.Trim();
        var events = (await _store.GetDocumentEventsAsync(request.TenantId, from, to, ErrorActions.Keys.ToArray(), cancellationToken))
            .Select(ToItem)
            .Where(x => level is null || x.Event.Equals(level, StringComparison.OrdinalIgnoreCase))
            .Where(x => string.IsNullOrWhiteSpace(request.Schema) || string.Equals(x.Schema, request.Schema.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(x => string.IsNullOrEmpty(search)
                || x.TransactionId.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.TransactionName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Date).ThenBy(x => x.TransactionId)
            .ToArray();

        if (request.Csv)
        {
            var rows = events.Take(CsvRowLimit).ToArray();
            return new ErrorLogResult(new ErrorLogPageDto { Total = events.Length }, ToCsv(rows), events.Length > CsvRowLimit);
        }

        var page = new ErrorLogPageDto
        {
            Items = events.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArray(),
            Total = events.Length,
            Page = request.Page,
            PageSize = request.PageSize
        };
        return new ErrorLogResult(page, null, false);
    }

    public static ErrorLogItemDto ToItem(DocumentEventRow row)
    {
        var label = HistoryEventTypes.Catalogue.TryGetValue(row.Action, out var definition) ? definition.Label : row.Action;
        var message = row.Metadata.GetValueOrDefault(HistoryEventTypes.ErrorMetadata.Message);
        return new ErrorLogItemDto
        {
            Date = row.At,
            TransactionId = row.DocumentId,
            TransactionName = row.DocumentName,
            Event = ErrorActions.GetValueOrDefault(row.Action, "Error"),
            Schema = row.SchemaName,
            Step = StepOf(row.Action),
            Description = string.IsNullOrWhiteSpace(message) ? label : $"{label}: {message}"
        };
    }

    public static string StepOf(string action) => action switch
    {
        _ when action.StartsWith("Ocr", StringComparison.Ordinal) => "OCR",
        _ when action.StartsWith("Classification", StringComparison.Ordinal) => "Classify",
        _ when action.StartsWith("Extraction", StringComparison.Ordinal) => "Extract",
        _ when action.StartsWith("Validation", StringComparison.Ordinal) => "Validate",
        _ when action.StartsWith("Review", StringComparison.Ordinal) => "Review",
        _ when action.StartsWith("Export", StringComparison.Ordinal) => "Export",
        _ => "Processing"
    };

    public static string ToCsv(IEnumerable<ErrorLogItemDto> rows)
    {
        var csv = new StringBuilder("Date,Transaction ID,Transaction,Event,Schema,Step,Description\r\n");
        foreach (var r in rows)
        {
            csv.Append(string.Join(',',
                MetricDefinitions.CsvCell(MetricDefinitions.Format(r.Date)),
                MetricDefinitions.CsvCell(r.TransactionId.ToString()),
                MetricDefinitions.CsvCell(r.TransactionName),
                MetricDefinitions.CsvCell(r.Event),
                MetricDefinitions.CsvCell(r.Schema),
                MetricDefinitions.CsvCell(r.Step),
                MetricDefinitions.CsvCell(r.Description))).Append("\r\n");
        }

        return csv.ToString();
    }
}
