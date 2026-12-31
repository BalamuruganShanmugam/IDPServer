using BoldIdp.SharedKernel;

namespace BoldIdp.Contracts.Common
{
    public sealed class ApiResponse<T>
    {
        public bool Succeeded { get; init; }

        public string Message { get; init; } = string.Empty;

        public string CorrelationId { get; init; } = string.Empty;

        public T? Data { get; init; }

        public IReadOnlyCollection<string> Errors { get; init; } = Array.Empty<string>();

        /// <summary>How many items match in all, when <see cref="Data"/> holds one page. Sent as the X-Total-Count header, not in the body.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public int? TotalCount { get; init; }

        public static ApiResponse<T> Success(T data, string message = "Success", int? totalCount = null) => new()
        {
            Succeeded = true,
            TotalCount = totalCount,
            Message = message,
            CorrelationId = CorrelationContext.Current ?? string.Empty,
            Data = data,
            Errors = Array.Empty<string>()
        };

        public static ApiResponse<T> Failure(string message, params string[] errors) => new()
        {
            Succeeded = false,
            Message = message,
            CorrelationId = CorrelationContext.Current ?? string.Empty,
            Data = default,
            Errors = errors
        };
    }

    public sealed record PagedResponse<T>(IReadOnlyCollection<T> Items, int PageNumber, int PageSize, int TotalCount);
}

namespace BoldIdp.Contracts.Documents
{
    public sealed record UploadDocumentRequest
    {
        public Guid TenantId { get; init; }

        public Guid? UserId { get; init; }

        public string FileName { get; init; } = string.Empty;

        public string ContentType { get; init; } = string.Empty;

        public byte[] ContentBytes { get; init; } = Array.Empty<byte>();

        public string? SourceSystem { get; init; }

        public string? SourceDocumentType { get; init; }
    }

    public sealed record UploadDocumentResponse
    {
        public Guid DocumentId { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public string Message { get; init; } = string.Empty;
    }

    public sealed record DocumentStatusDto
    {
        public Guid DocumentId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        public string DocumentType { get; init; } = string.Empty;

        public string? SchemaName { get; init; }

        public string? SchemaVersion { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double Confidence { get; init; }

        public DateTime StartTime { get; init; }

        public DateTime LastUpdated { get; init; }

        public string DurationLabel { get; init; } = string.Empty;

        public IReadOnlyCollection<string> Messages { get; init; } = Array.Empty<string>();
    }

    public sealed record DocumentClassificationDto
    {
        public Guid DocumentId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        public double Confidence { get; init; }

        public string ClassificationModel { get; init; } = string.Empty;

        public string ClassificationVersion { get; init; } = string.Empty;

        public string ClassificationStatus { get; init; } = string.Empty;

        public DateTime ClassifiedAt { get; init; }

        public bool AllowOverride { get; init; }

        public List<string> CandidateClasses { get; init; } = [];
    }

    public sealed record DocumentClassificationOverrideRequest
    {
        public string DocumentType { get; init; } = string.Empty;

        public string Reason { get; init; } = string.Empty;
    }

    public sealed record DocumentExtractionDto
    {
        public Guid DocumentId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double OverallConfidence { get; init; }

        public DateTime ExtractedAt { get; init; }

        public DateTime ExtractedAtUtc { get; init; }

        public string ExtractionEngine { get; init; } = string.Empty;

        public string ExtractionVersion { get; init; } = string.Empty;

        public int TotalFields { get; init; }

        public int HighConfidenceFields { get; init; }

        public int MediumConfidenceFields { get; init; }

        public int LowConfidenceFields { get; init; }

        public List<ExtractedFieldDto> Fields { get; init; } = [];
    }

    public sealed record DocumentViewerMetadataDto
    {
        /// <summary>Where the document's exports stand, for everyone who may open the document.</summary>
        public DocumentExportDto? Export { get; init; }

        public Guid DocumentId { get; init; }

        public Guid TenantId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        public string OriginalFileName { get; init; } = string.Empty;

        public string DisplayFileName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public string ContentType { get; init; } = string.Empty;

        public long ContentLength { get; init; }

        public int Version { get; init; }

        public string CreatedBy { get; init; } = string.Empty;

        public DateTime CreatedAt { get; init; }

        public DateTimeOffset UploadedAtUtc { get; init; }

        public DateTimeOffset UpdatedAtUtc { get; init; }

        public bool CanOpen { get; init; }

        public bool CanDownload { get; init; }

        public string ViewerUrl { get; init; } = string.Empty;

        /// <summary>URL the review viewer loads. It serves a PDF for every upload type; images are converted on the way out.</summary>
        public string ViewerDocumentUrl { get; init; } = string.Empty;

        /// <summary>True when the uploaded file is an image that the viewer URL serves as a converted PDF.</summary>
        public bool IsConvertedToPdf { get; init; }

        public string DownloadUrl { get; init; } = string.Empty;

        public string AccessMode { get; init; } = string.Empty;

        public IReadOnlyCollection<string> AvailableActions { get; init; } = Array.Empty<string>();
    }

    public sealed record DocumentContentInfoDto
    {
        public Guid DocumentId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        public string ContentType { get; init; } = string.Empty;

        public string ViewerUrl { get; init; } = string.Empty;

        public bool DocumentAvailable { get; init; }

        public bool CanDownload { get; init; }
    }

    public sealed record DocumentViewerHighlightDto
    {
        public string FieldName { get; init; } = string.Empty;

        public string FieldValue { get; init; } = string.Empty;

        public int PageNumber { get; init; }

        public double Confidence { get; init; }

        public string HighlightClass { get; init; } = string.Empty;

        public string BoundingBoxReference { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;

        public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
    }

    public sealed record DocumentViewerWorkspaceSummaryDto
    {
        public Guid DocumentId { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double OverallConfidence { get; init; }

        public int HighlightCount { get; init; }

        public int HighConfidenceHighlights { get; init; }

        public int MediumConfidenceHighlights { get; init; }

        public int LowConfidenceHighlights { get; init; }

        public bool HasContent { get; init; }
    }

    public sealed record DocumentViewerWorkspaceDto
    {
        public DocumentViewerMetadataDto Metadata { get; init; } = new();

        public DocumentViewerWorkspaceSummaryDto Summary { get; init; } = new();

        public IReadOnlyCollection<DocumentViewerHighlightDto> Highlights { get; init; } = Array.Empty<DocumentViewerHighlightDto>();

        public IReadOnlyCollection<string> AvailableActions { get; init; } = Array.Empty<string>();
    }

    public sealed record DocumentAssignmentDto
    {
        public string AssignedTo { get; init; } = string.Empty;

        public DateTimeOffset AssignedAtUtc { get; init; }

        public DateTimeOffset DueDateUtc { get; init; }

        public int Priority { get; init; }

        public string ReviewStatus { get; init; } = string.Empty;
    }

    public sealed record DocumentInboxItemDto
    {
        public Guid DocumentId { get; init; }

        public Guid TenantId { get; init; }

        public string FileName { get; init; } = string.Empty;

        public string OriginalFileName { get; init; } = string.Empty;

        public string DisplayFileName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned. Alias of <c>Schema</c>.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        /// <summary>Backward-compatible alias of <c>SchemaName</c>.</summary>
        public string? Schema { get; init; }


        public string BusinessStatus { get; init; } = string.Empty;

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double ExtractionConfidence { get; init; }

        public string SourceSystem { get; init; } = string.Empty;

        public string AssignedTo { get; init; } = string.Empty;

        public bool RequiresReview { get; init; }

        public string ExtractionEngine { get; init; } = string.Empty;

        public string ExtractionVersion { get; init; } = string.Empty;

        public string ReviewStatus { get; init; } = string.Empty;

        public DateTime CreatedAt { get; init; }

        public DateTimeOffset UploadedAtUtc { get; init; }

        public DateTimeOffset UpdatedAtUtc { get; init; }

        public DateTimeOffset? AssignedAtUtc { get; init; }

        public DateTimeOffset? DueDateUtc { get; init; }

        public int Priority { get; init; }

        /// <summary>Failed documents only: the last error recorded in the document history (ST-011, Home "Needs your attention"). Null otherwise.</summary>
        public string? FailureReason { get; init; }
    }

    public sealed record DocumentReviewWorkspaceDto
    {
        public DocumentSummaryDto Document { get; init; } = new();

        public LifecycleDto Lifecycle { get; init; } = new();

        public ClassificationSummaryDto Classification { get; init; } = new();

        public ExtractionSummaryDto Extraction { get; init; } = new();

        public ViewerContextDto Viewer { get; init; } = new();

        public ReviewContextDto Review { get; init; } = new();

        public PermissionDto Permissions { get; init; } = new();
    }

    public sealed record DocumentDashboardSummaryDto
    {
        public int Total { get; init; }

        public int Processing { get; init; }

        public int NeedsReview { get; init; }

        /// <summary>Canonical-name alias of <see cref="NeedsReview"/> (Document.Status == ReviewRequired).</summary>
        public int ReviewRequired { get; init; }

        public int Ready { get; init; }

        public int Completed { get; init; }

        public int Failed { get; init; }

        /// <summary>Documents with Document.Status == Archived (terminal, read-only).</summary>
        public int Archived { get; init; }

        /// <summary>Documents with Document.Status == Rejected (a reviewer rejected the extraction).</summary>
        public int Rejected { get; init; }
    }

    /// <summary>Where a document's exports stand. Not the exports themselves: those need Review.Read.</summary>
    public sealed record DocumentExportDto
    {
        /// <summary>NotExported, Exporting, PartlyExported, Waiting (its destinations are paused), Exported or ExportFailed.</summary>
        public string Status { get; init; } = string.Empty;

        public int Delivered { get; init; }

        public int Failed { get; init; }

        /// <summary>Waiting for a paused destination.</summary>
        public int Paused { get; init; }

        public int Sending { get; init; }

        public int Total { get; init; }

        /// <summary>The export to open: a failed one first.</summary>
        public Guid? ExportId { get; init; }

        /// <summary>A failed export can be sent again.</summary>
        public bool CanRetry { get; init; }
    }

    public sealed record DocumentRepositoryDto
    {
        /// <summary>Set by the document list and the document page; null elsewhere.</summary>
        public DocumentExportDto? Export { get; init; }

        /// <summary>True when the document was approved automatically (Phase 1 auto approval, S-012).</summary>
        public bool AutoApproved { get; init; }

        /// <summary>Why processing failed, shown on the Failed status; null unless the document is Failed.</summary>
        public string? FailureReason { get; init; }
        public Guid DocumentId { get; init; }

        public Guid TenantId { get; init; }

        public string DocumentName { get; init; } = string.Empty;

        public string FileName { get; init; } = string.Empty;

        public string OriginalFileName { get; init; } = string.Empty;

        public string DisplayFileName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Backward-compatible alias of <c>SchemaName</c>.</summary>
        public string? Schema { get; init; }

        public string BusinessStatus { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;

        public DateTimeOffset ReceivedAt { get; init; }

        public int Version { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double Confidence { get; init; }

        public string CreatedBy { get; init; } = string.Empty;

        public DateTime CreatedAt { get; init; }

        public DateTimeOffset UploadedAtUtc { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        public int PageCount { get; init; }

        public string UploadedBy { get; init; } = string.Empty;

        public DateTime UpdatedAt { get; init; }

        public string ExtractionVersion { get; init; } = string.Empty;

        public bool ReviewRequired { get; init; }

        public bool HasReview { get; init; }

        public Guid? ReviewId { get; init; }

        /// <summary>Review status (NeedsReview, InReview, ...) of the document's newest review; null when it has none.</summary>
        public string? ReviewStatus { get; init; }

        /// <summary>The reason's explanation shown in the details view. Null when there is no file-level reason.</summary>
        public string? FailureDescription { get; init; }

        /// <summary>What the user should do next, for a file-level reason (for example "Upload a new valid document."). Null otherwise.</summary>
        public string? FailureNextStep { get; init; }

        /// <summary>False when reprocessing cannot help (blank or corrupted file). True otherwise.</summary>
        public bool CanReprocess { get; init; } = true;
    }

    public sealed record DocumentRepositoryViewDto
    {
        public IReadOnlyCollection<DocumentRepositoryDto> Items { get; init; } = Array.Empty<DocumentRepositoryDto>();

        public int TotalCount { get; init; }

        public DateTimeOffset? LastUpdated { get; init; }

        // Sent only with a paged answer. A client that sees "page" does not page the items itself.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? Page { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? PageSize { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? TotalItems { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? PageCount { get; init; }

        /// <summary>Counts over every document the caller may see, before the filters.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DocumentListMetricsDto? Metrics { get; init; }

        /// <summary>The completed documents among the matching ones, by how they were approved.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DocumentApprovalCountsDto? ApprovalCounts { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DocumentFilterOptionsDto? FilterOptions { get; init; }
    }

    public sealed record DocumentListMetricsDto(int TotalDocuments, int ProcessingDocuments, int NeedsReviewDocuments, int InReviewDocuments, int CompletedDocuments, int RejectedDocuments, int FailedDocuments);

    public sealed record DocumentApprovalCountsDto(int All, int Auto, int Reviewed);

    /// <summary>The values the Documents page offers in its filters.</summary>
    public sealed record DocumentFilterOptionsDto(IReadOnlyList<string> DocumentTypes, IReadOnlyList<string> SchemaNames, IReadOnlyList<string> Sources);

    public sealed record DocumentConfidenceDto(Guid DocumentId, string DisplayFileName, decimal? ClassificationConfidence, double Confidence);

    /// <summary>The documents of the home page and how many arrived on each day, oldest first.</summary>
    public sealed record HomeDocumentsDto(IReadOnlyList<DocumentInboxItemDto> Documents, IReadOnlyList<int> ReceivedPerDay);

    public sealed record OcrResultResponse
    {
        public Guid DocumentId { get; init; }

        public string ProviderName { get; init; } = string.Empty;

        public string RawText { get; init; } = string.Empty;

        public decimal ConfidenceScore { get; init; }

        public DateTimeOffset ProcessedAtUtc { get; init; }
    }

    public sealed record ExtractedFieldDto
    {
        public Guid FieldId { get; init; }

        public string FieldName { get; init; } = string.Empty;

        public string FieldValue { get; init; } = string.Empty;

        public double Confidence { get; init; }

        public int PageNumber { get; init; }

        public string Source { get; init; } = string.Empty;

        public string ValidationStatus { get; init; } = string.Empty;

        public string BoundingBoxReference { get; init; } = string.Empty;

        public LocationMetadata? LocationMetadata { get; init; }

        public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();

        /// <summary>REQ-3: the label as written on the document when schema matching renamed the field; null otherwise.</summary>
        public string? SourceLabel { get; init; }

        /// <summary>The schema path the field is placed on, as in review (dotted; a table cell's path is "Table.Column"); null when unplaced.</summary>
        public string? SchemaPath { get; init; }

        /// <summary>1-based row of a table cell, as in review; null outside tables.</summary>
        public int? RowIndex { get; init; }
    }

    public sealed record LocationMetadata
    {
        public int PageNumber { get; init; }

        public decimal X { get; init; }

        public decimal Y { get; init; }

        public decimal Width { get; init; }

        public decimal Height { get; init; }

        /// <summary>Page size in the same unit as the bounds, when the extractor reported it. Omitted from JSON when absent.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public decimal? PageWidth { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public decimal? PageHeight { get; init; }
    }

    public sealed record FieldHighlightDto
    {
        public Guid FieldId { get; init; }

        public string FieldName { get; init; } = string.Empty;

        public int PageNumber { get; init; }

        public string LocationMetadata { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;

        public double Confidence { get; init; }

        public string DocumentType { get; init; } = string.Empty;
    }

    public sealed record ExtractionResultResponse
    {
        public Guid DocumentId { get; init; }

        public string ProviderName { get; init; } = string.Empty;

        public IReadOnlyCollection<ExtractedFieldDto> Fields { get; init; } = Array.Empty<ExtractedFieldDto>();

        public string? RawJson { get; init; }

        public DateTimeOffset ProcessedAtUtc { get; init; }
    }

    public sealed record DocumentSummaryDto
    {
        public Guid DocumentId { get; init; }

        public Guid TenantId { get; init; }

        public string FileName { get; init; } = string.Empty;

        public string DocumentName { get; init; } = string.Empty;

        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned. Alias of <c>Schema</c>.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        /// <summary>Backward-compatible alias of <c>SchemaName</c>.</summary>
        public string? Schema { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double Confidence { get; init; }

        public long FileSize { get; init; }

        public string CreatedBy { get; init; } = string.Empty;

        public DateTime CreatedAt { get; init; }

        public string Source { get; init; } = string.Empty;

        public DateTimeOffset UploadedAtUtc { get; init; }
    }

    public sealed record LifecycleDto
    {
        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public string BusinessStatus { get; init; } = string.Empty;

        public int Progress { get; init; }

        public DateTimeOffset LastUpdated { get; init; }
    }

    public sealed record ClassificationSummaryDto
    {
        /// <summary>Persisted document type. Null until classification has been persisted.</summary>
        public string? DocumentType { get; init; }

        /// <summary>Persisted classification confidence on the 0 to 1 scale. Null until classification has been persisted.</summary>
        public decimal? ClassificationConfidence { get; init; }

        /// <summary>Persisted schema name. Null until a schema has been assigned.</summary>
        public string? SchemaName { get; init; }

        /// <summary>Persisted schema version. Null until a schema has been assigned.</summary>
        public string? SchemaVersion { get; init; }

        public double Confidence { get; init; }

        public string ModelName { get; init; } = string.Empty;

        public DateTimeOffset ClassifiedAt { get; init; }
    }

    public sealed record ExtractionSummaryDto
    {
        public double OverallConfidence { get; init; }

        public int HighConfidenceFields { get; init; }

        public int MediumConfidenceFields { get; init; }

        public int LowConfidenceFields { get; init; }

        public int FieldCount { get; init; }

        public DateTimeOffset ExtractedAtUtc { get; init; }

        public string ExtractionEngine { get; init; } = string.Empty;

        public string ExtractionVersion { get; init; } = string.Empty;

        public IReadOnlyCollection<ExtractedFieldDto> Fields { get; init; } = Array.Empty<ExtractedFieldDto>();
    }

    public sealed record ViewerContextDto
    {
        public string DocumentUrl { get; init; } = string.Empty;

        public string ViewerUrl { get; init; } = string.Empty;

        public bool DocumentAvailable { get; init; }

        public int PageCount { get; init; }

        public bool HighlightSupported { get; init; }

        public bool CanDownload { get; init; }

        public bool CanPrint { get; init; }
    }

    public sealed record ReviewContextDto
    {
        public string ReviewStatus { get; init; } = string.Empty;

        public string AssignedTo { get; init; } = string.Empty;

        public DateTimeOffset? AssignedAt { get; init; }

        public bool RequiresReview { get; init; }

        public int ModifiedFieldCount { get; init; }

        public DateTimeOffset? ReviewStartedAt { get; init; }
    }

    public sealed record PermissionDto
    {
        public bool CanView { get; init; }

        public bool CanDownload { get; init; }

        public bool CanReview { get; init; }

        public bool CanApprove { get; init; }

        public bool CanReject { get; init; }

        public bool CanEditFields { get; init; }
    }

    public sealed record DashboardResponse
    {
        public int TotalDocuments { get; init; }

        public int UploadedDocuments { get; init; }

        public int OcrCompletedDocuments { get; init; }

        public int ExtractionCompletedDocuments { get; init; }

        public int FailedDocuments { get; init; }

        public IReadOnlyCollection<DocumentSummaryDto> RecentDocuments { get; init; } = Array.Empty<DocumentSummaryDto>();
    }

    public sealed record ReviewFieldDto
    {
        public string FieldName { get; init; } = string.Empty;

        public string OriginalValue { get; init; } = string.Empty;

        public string CurrentValue { get; init; } = string.Empty;

        public double Confidence { get; init; }

        public bool IsModified { get; init; }

        public string ValidationStatus { get; init; } = string.Empty;

        public string ValidationMessage { get; init; } = string.Empty;
    }

    public sealed record DocumentReviewDto
    {
        public string DocumentId { get; init; } = string.Empty;

        public string DocumentName { get; init; } = string.Empty;

        public string DocumentType { get; init; } = string.Empty;

        public string? SchemaName { get; init; }

        public string? SchemaVersion { get; init; }

        public string DocumentStatus { get; init; } = string.Empty;

        public string CurrentStage { get; init; } = string.Empty;

        public int Progress { get; init; }

        public double ClassificationConfidence { get; init; }

        public decimal ExtractionConfidence { get; init; }

        public string ReviewStatus { get; init; } = string.Empty;

        public DateTime CreatedAt { get; init; }

        public DateTime LastUpdated { get; init; }

        public IReadOnlyCollection<ReviewFieldDto> Fields { get; init; } = Array.Empty<ReviewFieldDto>();
    }

    public sealed record ReviewFieldUpdateRequest
    {
        public string FieldName { get; init; } = string.Empty;

        public string CurrentValue { get; init; } = string.Empty;

        public string? ValidationStatus { get; init; }

        public string? ValidationMessage { get; init; }
    }

    public sealed record ReviewFieldsRequest
    {
        public IReadOnlyCollection<ReviewFieldUpdateRequest> Fields { get; init; } = Array.Empty<ReviewFieldUpdateRequest>();
    }

    public sealed record ReviewSaveRequest
    {
        public string? Comments { get; init; }
    }

    /// <summary>The older approve address. It needs what POST /reviews/{id}/approve needs; changed values are saved with the draft first.</summary>
    public sealed record ReviewApproveRequest
    {
        public string? Comments { get; init; }

        public string? RowVersion { get; init; }

        public string? OverrideReason { get; init; }

        public Guid? CorrelationId { get; init; }

        public Guid? SessionId { get; init; }

        public long? LockGeneration { get; init; }
    }

    public sealed record ReviewRejectRequest
    {
        public string Reason { get; init; } = string.Empty;

        public string? Comments { get; init; }
    }
}