namespace BoldIdp.Contracts.Monitoring
{
    /// <summary>Home and Analytics KPIs (ST-011). Rates are 0-100 with one decimal, or null when the period has no data.</summary>
    public sealed record AnalyticsSummaryDto
    {
        public string Range { get; init; } = "7d";
        public int DocumentsToday { get; init; }
        public int DocumentsYesterday { get; init; }
        public double? StpRate { get; init; }
        public double? StpRatePrevious { get; init; }
        public int WaitingForReview { get; init; }
        public int EstimatedReviewMinutes { get; init; }
        public double? AverageTimeToCompleteSeconds { get; init; }
        public double? AverageTimeToCompleteSecondsPrevious { get; init; }
        public double? ClassifierAccuracy { get; init; }
        public double? FieldAccuracy { get; init; }
        public double? DocumentsWithoutCorrections { get; init; }
        public DateTimeOffset GeneratedAt { get; init; }
    }

    public sealed record TimePointDto(DateTimeOffset Bucket, double Value);

    public sealed record TimeseriesDto
    {
        public string Metric { get; init; } = string.Empty;
        public string Range { get; init; } = string.Empty;
        public string Interval { get; init; } = string.Empty;
        public IReadOnlyList<TimePointDto> Points { get; init; } = Array.Empty<TimePointDto>();
    }

    public sealed record FieldCorrectionDto(string FieldName, string DisplayName, int CorrectedCount, int ReviewCount, double? Share);

    public sealed record SourceShareDto(string Source, int Count, double? Share);

    public sealed record PipelineStageCountDto(string Stage, int Count);

    public sealed record MonitorSchemaRowDto
    {
        public string SchemaName { get; init; } = string.Empty;
        /// <summary>Process or Classification.</summary>
        public string Kind { get; init; } = "Process";
        public int Queue { get; init; }
        public int ThroughputPerHour { get; init; }
        public double? StpRate { get; init; }
        public double? Accuracy { get; init; }
        /// <summary>Healthy or Stuck.</summary>
        public string Health { get; init; } = "Healthy";
    }

    public sealed record MonitorOverviewDto
    {
        public IReadOnlyList<MonitorSchemaRowDto> Rows { get; init; } = Array.Empty<MonitorSchemaRowDto>();
        public DateTimeOffset GeneratedAt { get; init; }
    }

    public sealed record SchemaHealthDto
    {
        public string SchemaPackageId { get; init; } = string.Empty;
        public string SchemaName { get; init; } = string.Empty;
        public string DocumentType { get; init; } = string.Empty;
        /// <summary>Prebuilt or Custom.</summary>
        public string Source { get; init; } = string.Empty;
        public double? Accuracy { get; init; }
        public int ReviewedDocuments { get; init; }
        /// <summary>Healthy, NeedsAttention, Unhealthy or InsufficientData.</summary>
        public string Label { get; init; } = "InsufficientData";
    }

    public sealed record ErrorLogItemDto
    {
        public DateTimeOffset Date { get; init; }
        public Guid TransactionId { get; init; }
        public string TransactionName { get; init; } = string.Empty;
        /// <summary>Error or Warning.</summary>
        public string Event { get; init; } = "Error";
        public string? Schema { get; init; }
        public string Step { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
    }

    public sealed record ErrorLogPageDto
    {
        public IReadOnlyList<ErrorLogItemDto> Items { get; init; } = Array.Empty<ErrorLogItemDto>();
        public int Total { get; init; }
        public int Page { get; init; }
        public int PageSize { get; init; }
    }
}
