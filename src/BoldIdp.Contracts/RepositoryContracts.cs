namespace BoldIdp.Contracts.Documents
{
    public sealed record LifecycleStepDto
    {
        public string Name { get; init; } = string.Empty;
        public bool Completed { get; init; }
        public bool Current { get; init; }
        public bool Failed { get; init; }
        public DateTime? CompletedAt { get; init; }
    }

    public sealed record RepositoryLifecycleDto
    {
        public string CurrentState { get; init; } = string.Empty;
        public int CurrentStep { get; init; }
        public int TotalSteps { get; init; }
        public List<LifecycleStepDto> Steps { get; init; } = [];
    }

    public sealed record RepositorySummaryDto
    {
        public int TotalFields { get; init; }
        public decimal AverageConfidence { get; init; }
        public int LowConfidenceFields { get; init; }
        public bool RequiresReview { get; init; }
    }

    public sealed record BoundingBoxDto
    {
        public int Page { get; init; }
        public decimal X { get; init; }
        public decimal Y { get; init; }
        public decimal Width { get; init; }
        public decimal Height { get; init; }
    }

    public sealed record RepositoryFieldDto
    {
        public Guid FieldId { get; init; }
        public string FieldName { get; init; } = string.Empty;
        public string FieldValue { get; init; } = string.Empty;
        public double Confidence { get; init; }
        public int PageNumber { get; init; }
        public BoundingBoxDto? BoundingBox { get; init; }
        public bool NeedsReview { get; init; }
    }

    public sealed record DocumentPermissionsDto
    {
        public bool CanDownload { get; init; }
        public bool CanExport { get; init; }
        public bool CanOpenReview { get; init; }
        public bool CanViewHistory { get; init; }
    }

    public sealed record DocumentReviewInfoDto
    {
        public bool HasReview { get; init; }
        public Guid? ReviewId { get; init; }
        public string? ReviewStatus { get; init; }
    }

    /// <summary>Field value snapshot of a history field change. Same shape as the review audit's value DTO.</summary>
    public sealed record DocumentHistoryFieldValueDto(string? FieldValue, string? ValidationStatus, string? LocationMetadata);

    /// <summary>Structured before/after of one field. Same shape as the review audit's <c>fieldChanges</c> items.</summary>
    public sealed record DocumentHistoryFieldChangeDto(Guid FieldId, string? FieldName, DocumentHistoryFieldValueDto Before, DocumentHistoryFieldValueDto After);

    public sealed record DocumentHistoryEventDto
    {
        public string EventType { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string User { get; init; } = string.Empty;
        public DateTime Timestamp { get; init; }
        public Guid DocumentId { get; init; }
        public Guid? ReviewId { get; init; }
        public string? CorrelationId { get; init; }
        public string Category { get; init; } = "System";
        public string Source { get; init; } = "Document";
        public IReadOnlyDictionary<string, string> AdditionalMetadata { get; init; } = new Dictionary<string, string>();

        /// <summary>Structured before/after for field-level events; empty for every other event. <see cref="AdditionalMetadata"/> is unchanged.</summary>
        public IReadOnlyList<DocumentHistoryFieldChangeDto> FieldChanges { get; init; } = Array.Empty<DocumentHistoryFieldChangeDto>();
    }

    public sealed record DocumentInvestigationDto
    {
        public DocumentRepositoryDto Document { get; init; } = new();
        public RepositorySummaryDto Summary { get; init; } = new();
        public RepositoryLifecycleDto Lifecycle { get; init; } = new();
        public DocumentPermissionsDto Permissions { get; init; } = new();
        public DocumentReviewInfoDto ReviewInfo { get; init; } = new();
    }
}
