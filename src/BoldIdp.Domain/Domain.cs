using BoldIdp.SharedKernel;

namespace BoldIdp.Domain;

public enum DocumentStatus
{
    Uploaded = 0,
    Processing = 1,
    ReviewRequired = 2,
    Completed = 3,
    Failed = 4,
    Ready = 5,

    /// <summary>Terminal, read-only state reached only from <see cref="Completed"/> (S005R FR-1).</summary>
    Archived = 6,

    /// <summary>Terminal review outcome reached from <see cref="ReviewRequired"/> when a reviewer rejects the document; it can be sent back to <see cref="Processing"/>.</summary>
    Rejected = 7
}

/// <summary>
/// Raised when a lifecycle transition is rejected by <see cref="DocumentContext.TransitionTo"/>: an unlisted move, an
/// Archived (read-only) document, or missing classification/schema metadata (S005R FR-1, FR-8).
/// </summary>
public sealed class DocumentLifecycleException : BoldIdpException
{
    public DocumentLifecycleException(string message, DocumentStatus from, DocumentStatus to, bool metadataNotReady = false)
        : base(message)
    {
        From = from;
        To = to;
        MetadataNotReady = metadataNotReady;
    }

    public DocumentStatus From { get; }

    public DocumentStatus To { get; }

    /// <summary>True when the move was blocked by the metadata-before-visibility guard (processing records WorkflowFailed).</summary>
    public bool MetadataNotReady { get; }
}

public enum ProcessingStage
{
    Registered = 0,
    Queued = 1,
    OCRProcessing = 2,
    OCRCompleted = 3,
    ClassificationProcessing = 4,
    ClassificationCompleted = 5,
    ExtractionProcessing = 6,
    ExtractionCompleted = 7,
    ValidationRequired = 8,
    Approved = 9,
    Completed = 10,
    Failed = 11,
    InReview = 12,
    Rejected = 13,
    ReprocessRequired = 14
}

public enum ReviewStatus
{
    Pending = 0,
    InReview = 1,
    Saved = 2,
    Approved = 3,
    Rejected = 4,
    ReprocessRequired = 5
}

public sealed class DocumentContext
{
    public DocumentContext()
    {
        Id = Guid.NewGuid();
        AuditTrail = new List<AuditEntry>();
    }

    public DocumentContext(
        Guid tenantId,
        string fileName,
        string contentType,
        long contentLength,
        string? sourceSystem = null,
        string? sourceDocumentType = null,
        string? createdBy = null,
        string? displayFileName = null,
        int version = 1,
        ProcessingStage currentStage = ProcessingStage.Registered)
        : this()
    {
        TenantId = tenantId;
        OriginalFileName = fileName;
        FileName = fileName;
        DisplayFileName = displayFileName ?? fileName;
        ContentType = contentType;
        ContentLength = contentLength;
        SourceSystem = sourceSystem;
        SourceDocumentType = sourceDocumentType;
        CreatedBy = createdBy ?? string.Empty;
        CreatedAt = DateTime.UtcNow;
        Version = version;
        CurrentStage = currentStage;
        Status = DocumentStatus.Uploaded;
        UploadedAtUtc = DateTimeOffset.UtcNow;
        UploadedAt = UploadedAtUtc;
        FileSize = contentLength;
        UpdatedAtUtc = UploadedAtUtc;
    }

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid? UserId { get; set; }

    public string OriginalFileName { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public string DisplayFileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long ContentLength { get; set; }

    public string StoragePath { get; set; } = string.Empty;

    public long FileSize { get; set; }

    public string FileHash { get; set; } = string.Empty;

    public DateTimeOffset UploadedAt { get; set; }

    public byte[] ContentBytes { get; set; } = Array.Empty<byte>();

    public string? SourceSystem { get; set; }

    public string? SourceDocumentType { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public int Version { get; set; } = 1;

    public ProcessingStage CurrentStage { get; set; }

    /// <summary>
    /// The canonical lifecycle status (S005R FR-1). Application code must change it only through <see cref="TransitionTo"/>;
    /// the setter stays public only for rehydration and test seeding and an architecture test forbids writers in <c>src</c>.
    /// </summary>
    public DocumentStatus Status { get; set; }

    public DocumentStatus DocumentStatus
    {
        get => Status;
        set => Status = value;
    }

    private static readonly IReadOnlyDictionary<DocumentStatus, DocumentStatus[]> AllowedTransitions = new Dictionary<DocumentStatus, DocumentStatus[]>
    {
        [DocumentStatus.Uploaded] = new[] { DocumentStatus.Processing, DocumentStatus.Failed },
        [DocumentStatus.Processing] = new[] { DocumentStatus.Ready, DocumentStatus.ReviewRequired, DocumentStatus.Failed },
        [DocumentStatus.Ready] = new[] { DocumentStatus.Completed, DocumentStatus.Failed },
        [DocumentStatus.ReviewRequired] = new[] { DocumentStatus.Completed, DocumentStatus.Rejected, DocumentStatus.Processing, DocumentStatus.Failed },
        [DocumentStatus.Rejected] = new[] { DocumentStatus.Processing },
        [DocumentStatus.Completed] = new[] { DocumentStatus.Archived },
        [DocumentStatus.Failed] = new[] { DocumentStatus.Processing },
        [DocumentStatus.Archived] = Array.Empty<DocumentStatus>()
    };

    /// <summary>True when the lifecycle table allows the move from the current status (metadata is not considered).</summary>
    public bool CanTransitionTo(DocumentStatus targetStatus) =>
        AllowedTransitions.TryGetValue(Status, out var allowed) && Array.IndexOf(allowed, targetStatus) >= 0;

    /// <summary>
    /// The single guarded lifecycle path. Anything not in the FR-1 table is rejected, never coerced.
    /// </summary>
    /// <param name="targetStatus">The requested status.</param>
    /// <exception cref="DocumentLifecycleException">The move is not allowed, or Ready/ReviewRequired/Completed was requested without DocumentType, ClassificationConfidence, SchemaName and SchemaVersion (FR-8).</exception>
    public void TransitionTo(DocumentStatus targetStatus)
    {
        if (!CanTransitionTo(targetStatus))
        {
            throw new DocumentLifecycleException($"Lifecycle transition {Status} -> {targetStatus} is not allowed.", Status, targetStatus);
        }

        if (targetStatus is DocumentStatus.Ready or DocumentStatus.ReviewRequired or DocumentStatus.Completed)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(DocumentType)) missing.Add(nameof(DocumentType));
            if (ClassificationConfidence is not { } confidence || confidence < 0m || confidence > 1m) missing.Add(nameof(ClassificationConfidence));
            if (string.IsNullOrWhiteSpace(SchemaName)) missing.Add(nameof(SchemaName));
            if (string.IsNullOrWhiteSpace(SchemaVersion)) missing.Add(nameof(SchemaVersion));
            if (missing.Count > 0)
            {
                throw new DocumentLifecycleException(
                    $"Lifecycle transition {Status} -> {targetStatus} blocked: missing or invalid {string.Join(", ", missing)}.", Status, targetStatus, metadataNotReady: true);
            }
        }

        var previous = Status;
        Status = targetStatus;
        AddAudit(
            targetStatus == DocumentStatus.Archived ? HistoryEventTypes.DocumentArchived : HistoryEventTypes.DocumentStatusChanged,
            metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["from"] = previous.ToString(),
                ["to"] = targetStatus.ToString()
            });
    }

    /// <summary>Archived documents are read-only: reprocess, override and review commands call this first.</summary>
    /// <exception cref="DocumentLifecycleException">The document is Archived.</exception>
    public void EnsureNotArchived()
    {
        if (Status == DocumentStatus.Archived)
        {
            throw new DocumentLifecycleException($"Document {Id} is Archived and read-only.", Status, Status);
        }
    }

    public int Progress { get; set; }

    public DateTimeOffset UploadedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public string? CorrelationId { get; set; }

    public OcrResult? OcrResult { get; set; }

    public ExtractionResult? ExtractionResult { get; set; }

    public ClassificationResult? ClassificationResult { get; set; }

    /// <summary>Persisted platform document-type vocabulary key (max 128). Null until the document is classified; consumers read this and never re-derive it (FR-5).</summary>
    public string? DocumentType { get; set; }

    /// <summary>Persisted classification confidence on the 0.0-1.0 scale. Null until classified.</summary>
    public decimal? ClassificationConfidence { get; set; }

    /// <summary>Persisted origin of the classification: Engine, ManualOverride or Backfill.</summary>
    public string? ClassificationSource { get; set; }

    /// <summary>Persisted UTC time of the classification.</summary>
    public DateTimeOffset? ClassificationTimestamp { get; set; }

    /// <summary>Persisted name of the schema the document type resolved to, as reported by the classifier.</summary>
    public string? MatchedSchema { get; set; }

    /// <summary>Persisted schema name (max 128), resolved once from <see cref="DocumentType"/>. Null until processed; consumers read it and never recompute it.</summary>
    public string? SchemaName { get; set; }

    /// <summary>Persisted schema version (max 32), for example 1.0.</summary>
    public string? SchemaVersion { get; set; }

    /// <summary>Persisted schema source: System, Imported or TenantDefined.</summary>
    public string? SchemaSource { get; set; }

    public DocumentReviewAssignment? ReviewAssignment { get; set; }

    public List<ReviewField> ReviewFields { get; set; } = [];

    public string? ReviewComments { get; set; }

    public string? RejectionReason { get; set; }

    public DateTimeOffset? ReviewStartedAtUtc { get; set; }

    public DateTimeOffset? ReviewSavedAtUtc { get; set; }

    public DateTimeOffset? ReviewCompletedAtUtc { get; set; }

    public IReadOnlyCollection<AuditEntry> AuditTrail { get; }

    public void AddAudit(
        string action,
        string? actor = null,
        string? correlationId = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        DateTimeOffset? occurredAtUtc = null)
    {
        var trail = AuditTrail as List<AuditEntry>;
        var resolvedCorrelationId = correlationId ?? CorrelationContext.Current;
        var entry = new AuditEntry(Id, action, actor, resolvedCorrelationId);
        if (metadata is not null)
        {
            entry.Metadata = new Dictionary<string, string>(metadata, StringComparer.Ordinal);
        }

        if (occurredAtUtc is { } at)
        {
            entry.CreatedAtUtc = at;
        }

        trail?.Add(entry);
        CorrelationId = resolvedCorrelationId ?? CorrelationId;
        if (occurredAtUtc is null)
        {
            UpdatedAtUtc = DateTimeOffset.UtcNow;
        }
    }
}

public sealed class OcrResult
{
    public OcrResult()
    {
        Id = Guid.NewGuid();
    }

    public OcrResult(Guid documentId, string providerName, string rawText, decimal confidenceScore)
        : this()
    {
        DocumentId = documentId;
        ProviderName = providerName;
        RawText = rawText;
        ConfidenceScore = confidenceScore;
        ProcessedAtUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public string RawText { get; set; } = string.Empty;

    public decimal ConfidenceScore { get; set; }

    public DateTimeOffset ProcessedAtUtc { get; set; }

    /// <summary>
    /// Each OCR line with its position (image pixels), used during the same processing run to place field highlights on scanned images.
    /// Not stored: it is not part of the saved OCR result, so the stored format is unchanged.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<OcrTextLine> Lines { get; set; } = [];
}

/// <summary>
/// One line read by OCR and its box on the page, in image pixels, with the image's size so the box can be converted to the unit of another
/// reader of the same page (the data extractor reports points, three quarters of a pixel). The size is null when it could not be read.
/// <para>
/// The same shape carries a PDF's own text lines (from its text layer, in points, with the page size in points as the "image" size), so a
/// field on a PDF is highlighted as precisely as one on a scan. <see cref="Words"/> holds the line's words with their boxes, in the line's
/// unit, when the reader gave them; a highlight is then narrowed to the words of the value rather than the whole line.
/// </para>
/// </summary>
public sealed record OcrTextLine(int PageNumber, string Text, decimal X, decimal Y, decimal Width, decimal Height, decimal? ImageWidth = null, decimal? ImageHeight = null,
    IReadOnlyList<OcrTextWord>? Words = null);

/// <summary>One word of an <see cref="OcrTextLine"/> and its box, in the same unit as the line.</summary>
public sealed record OcrTextWord(string Text, decimal X, decimal Y, decimal Width, decimal Height);

/// <summary>Where an extraction's fields came from (IDP-EX-003).</summary>
public enum ExtractionSource
{
    /// <summary>The Syncfusion data extractor produced the fields.</summary>
    DataExtractor = 0,

    /// <summary>The extractor failed or returned nothing, so OCR or text parsing produced the fields.</summary>
    OcrTextFallback = 1,

    /// <summary>Nothing usable was produced; only document metadata (file name, type, size) describes the document.</summary>
    MetadataOnly = 2
}

/// <summary>Quality of an extraction as the processor must see it (IDP-EX-003): a real result, a fallback, or no business fields at all.</summary>
public enum ExtractionOutcome
{
    Real = 0,
    Fallback = 1,
    Empty = 2
}

/// <summary>
/// Facts about how an <see cref="ExtractionResult"/> was produced. <see cref="IsFallback"/> is true whenever the extractor did not produce the fields;
/// <see cref="FailureReason"/> then carries the exception type and message (or "NoOutput"), so a fallback is never mistaken for a normal result.
/// <see cref="StackTraceId"/> is the id under which the full stack trace was logged, so the audit entry and the log line can be joined.
/// </summary>
public sealed record ExtractionResultMetadata(ExtractionSource Source, bool IsFallback, string? FailureReason, string? ErrorType = null, string? StackTraceId = null)
{
    /// <summary>Results built outside the Syncfusion provider (tests, rehydrated data) are real unless stated otherwise.</summary>
    public static readonly ExtractionResultMetadata Real = new(ExtractionSource.DataExtractor, false, null);

    public static ExtractionResultMetadata Fallback(ExtractionSource source, string failureReason, string? errorType = null, string? stackTraceId = null) =>
        new(source, true, failureReason, errorType, stackTraceId);
}

public sealed class ExtractionResult
{
    public ExtractionResult()
    {
        Id = Guid.NewGuid();
        Fields = new Dictionary<string, string>();
        DetailedFields = Array.Empty<ExtractedField>();
    }

    public ExtractionResult(Guid documentId, string providerName, IReadOnlyDictionary<string, string> fields, IReadOnlyCollection<ExtractedField>? detailedFields = null, string? rawJson = null)
        : this()
    {
        DocumentId = documentId;
        ProviderName = providerName;
        Fields = new Dictionary<string, string>(fields);
        DetailedFields = detailedFields ?? Array.Empty<ExtractedField>();
        RawJson = rawJson;
        ProcessedAtUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public IReadOnlyDictionary<string, string> Fields { get; set; }

    public IReadOnlyCollection<ExtractedField> DetailedFields { get; set; }

    public decimal OverallConfidence { get; set; }

    public string? RawJson { get; set; }

    /// <summary>
    /// Provider-independent view of this extraction (FR-4B). Downstream stages must consume this and never <see cref="RawJson"/>.
    /// Defaults to the empty model; not persisted.
    /// </summary>
    public NormalizedExtractionResult Normalized { get; set; } = NormalizedExtractionResult.Empty;

    /// <summary>How this result was produced. Defaults to a real extraction; the Syncfusion provider sets it explicitly. Not persisted.</summary>
    public ExtractionResultMetadata Metadata { get; set; } = ExtractionResultMetadata.Real;

    public DateTimeOffset ProcessedAtUtc { get; set; }

    /// <summary>
    /// Real when the extractor produced at least one business field; Fallback when it did not but fields came from OCR or text;
    /// Empty when no business field exists at all. File name, content type and size never count as business fields.
    /// </summary>
    public ExtractionOutcome Outcome =>
        !DetailedFields.Any(f => ConfidenceCalculator.IsBusinessField(f.Name) && !string.IsNullOrWhiteSpace(f.Value)) ? ExtractionOutcome.Empty
        : Metadata.IsFallback ? ExtractionOutcome.Fallback
        : ExtractionOutcome.Real;
}

public sealed class DocumentExtraction
{
    public DocumentExtraction()
    {
        Id = Guid.NewGuid();
        Fields = new List<DocumentExtractionField>();
    }

    public DocumentExtraction(
        Guid documentId,
        string documentType,
        string extractionEngine,
        string extractionVersion,
        decimal overallConfidence,
        DateTimeOffset extractedAtUtc,
        IReadOnlyCollection<DocumentExtractionField>? fields = null,
        string? nativeMetadata = null,
        string? rawPayload = null)
        : this()
    {
        DocumentId = documentId;
        DocumentType = documentType;
        ExtractionEngine = extractionEngine;
        ExtractionVersion = extractionVersion;
        OverallConfidence = overallConfidence;
        ExtractedAtUtc = extractedAtUtc;
        NativeMetadata = nativeMetadata;
        RawPayload = rawPayload;
        if (fields is not null)
        {
            Fields = fields.ToList();
        }
    }

    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string DocumentType { get; set; } = string.Empty;

    public string ExtractionEngine { get; set; } = string.Empty;

    public string ExtractionVersion { get; set; } = string.Empty;

    public decimal OverallConfidence { get; set; }

    public DateTimeOffset ExtractedAtUtc { get; set; }

    public string? NativeMetadata { get; set; }

    public string? RawPayload { get; set; }

    /// <summary>
    /// How this extraction was produced (IDP-EX-003). Stored with the extraction so a fallback is still a fallback after it is saved and read back;
    /// it defaults to a real extraction for data created before the flag existed.
    /// </summary>
    public ExtractionResultMetadata ResultMetadata { get; set; } = ExtractionResultMetadata.Real;

    public List<DocumentExtractionField> Fields { get; set; }
}

public sealed class DocumentExtractionField
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ExtractionId { get; set; }

    public string FieldName { get; set; } = string.Empty;

    public string FieldValue { get; set; } = string.Empty;

    public decimal Confidence { get; set; }

    public int? PageNumber { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ValidationStatus { get; set; } = string.Empty;

    public string? LocationMetadata { get; set; }

    public string? ConfidenceSource { get; set; }

    /// <summary>REQ-3: the label as written on the document (null when the extracted name was kept). Stored with the review, not in the extraction table.</summary>
    public string? SourceLabel { get; set; }

    /// <summary>
    /// The place of the field in the extraction, from 0 (see <see cref="ExtractionFieldOrder"/>); null when it was stored before this was recorded.
    /// Only for the extraction table, which has no order of its own: a review keeps its fields as an ordered list.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? Position { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class FieldHighlight
{
    public Guid FieldId { get; set; }

    public string FieldName { get; set; } = string.Empty;

    public int PageNumber { get; set; }

    public string LocationMetadata { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public decimal Confidence { get; set; }

    public string DocumentType { get; set; } = string.Empty;
}

public static class ExtractionPersistenceMapper
{
    public static ExtractionResult ToExtractionResult(DocumentExtraction extraction)
    {
        var fields = ExtractedFieldNaming.ToFieldMap(extraction.Fields);
        var detailed = extraction.Fields.Select(field => new ExtractedField
        {
            Id = field.Id,
            Name = field.FieldName,
            Value = field.FieldValue,
            Confidence = field.Confidence / 100m,
            PageNumber = field.PageNumber,
            Source = field.Source,
            LocationMetadata = field.LocationMetadata,
            ConfidenceSource = field.ConfidenceSource
        }).ToList();

        return new ExtractionResult(extraction.DocumentId, extraction.ExtractionEngine, fields, detailed, extraction.RawPayload)
        {
            OverallConfidence = extraction.OverallConfidence,
            ProcessedAtUtc = extraction.ExtractedAtUtc,
            RawJson = extraction.RawPayload,
            Metadata = extraction.ResultMetadata
        };
    }

    public static DocumentExtraction ToDocumentExtraction(DocumentContext document)
    {
        var result = document.ExtractionResult;
        if (result is null)
        {
            return new DocumentExtraction(
                document.Id,
                document.SourceDocumentType ?? Path.GetFileNameWithoutExtension(document.DisplayFileName),
                ExtractionEngineNames.SyncfusionSmartDataExtraction,
                ExtractionEngineNames.SyncfusionSmartDataExtractionVersion,
                0m,
                document.UploadedAtUtc,
                Array.Empty<DocumentExtractionField>());
        }

        var fields = result.DetailedFields.Select((field, index) => new DocumentExtractionField
        {
            Id = field.Id,
            Position = index,
            ExtractionId = Guid.Empty,
            FieldName = field.Name,
            FieldValue = field.Value,
            Confidence = field.Confidence * 100m,
            PageNumber = field.PageNumber,
            Source = string.IsNullOrWhiteSpace(field.Source) ? result.ProviderName : field.Source,
            ValidationStatus = field.Confidence * 100m >= 90m ? "Validated" : field.Confidence * 100m >= 75m ? "PendingReview" : "NeedsReview",
            LocationMetadata = field.LocationMetadata,
            ConfidenceSource = field.ConfidenceSource,
            CreatedAtUtc = result.ProcessedAtUtc.UtcDateTime
        }).ToList();

        return new DocumentExtraction(
            document.Id,
            document.SourceDocumentType ?? Path.GetFileNameWithoutExtension(document.DisplayFileName),
            string.IsNullOrWhiteSpace(result.ProviderName) ? ExtractionEngineNames.SyncfusionSmartDataExtraction : result.ProviderName,
            ExtractionEngineNames.SyncfusionSmartDataExtractionVersion,
            result.DetailedFields.Count > 0
                ? ConfidenceCalculator.Overall(result.DetailedFields.Select(field => ((string?)field.Name, (string?)field.Value, field.Confidence))) * 100m
                : result.OverallConfidence,
            result.ProcessedAtUtc,
            fields,
            result.RawJson,
            result.RawJson)
        {
            ResultMetadata = result.Metadata
        };
    }
}

public sealed class ClassificationResult
{
    public ClassificationResult()
    {
        Id = Guid.NewGuid();
        CandidateClasses = Array.Empty<string>();
    }

    public ClassificationResult(
        Guid documentId,
        string documentType,
        decimal confidenceScore,
        string classificationModel,
        string classificationVersion,
        string classificationStatus,
        IReadOnlyCollection<string> candidateClasses,
        bool allowOverride = true)
        : this()
    {
        DocumentId = documentId;
        DocumentType = documentType;
        ConfidenceScore = confidenceScore;
        ClassificationModel = classificationModel;
        ClassificationVersion = classificationVersion;
        ClassificationStatus = classificationStatus;
        CandidateClasses = candidateClasses;
        AllowOverride = allowOverride;
        ClassifiedAtUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string DocumentType { get; set; } = string.Empty;

    public decimal ConfidenceScore { get; set; }

    public string ClassificationModel { get; set; } = string.Empty;

    public string ClassificationVersion { get; set; } = string.Empty;

    public string ClassificationStatus { get; set; } = string.Empty;

    public DateTimeOffset ClassifiedAtUtc { get; set; }

    public bool AllowOverride { get; set; } = true;

    public IReadOnlyCollection<string> CandidateClasses { get; set; }

    /// <summary>Confidence on the 0.0-1.0 scale (FR-4C). Additive: legacy <see cref="ConfidenceScore"/> is unchanged and the engine sets both to the same value.</summary>
    public decimal ClassificationConfidence { get; set; }

    /// <summary>Name of the schema the winning type resolves to (FR-4C); empty until set by the engine.</summary>
    public string MatchedSchema { get; set; } = string.Empty;

    /// <summary>UTC time of classification. Alias of <see cref="ClassifiedAtUtc"/>, so one value exists.</summary>
    public DateTimeOffset ClassificationTimestamp
    {
        get => ClassifiedAtUtc;
        set => ClassifiedAtUtc = value;
    }

    /// <summary>Who produced the result (FR-4C).</summary>
    public ClassificationSource ClassificationSource { get; set; } = ClassificationSource.Engine;

    /// <summary>Why a person must look at the chosen schema (ST-SCHSEL); null when the choice is clear and may skip review.</summary>
    public SchemaReviewReason? SchemaReview { get; set; }

    /// <summary>The best scored schemas, best first (ST-SCHSEL). Empty for results stored before 0001 and for types chosen without scores.</summary>
    public IReadOnlyCollection<SchemaCandidate> SchemaCandidates { get; set; } = Array.Empty<SchemaCandidate>();
}

/// <summary>A schema the rules scored for a document (ST-SCHSEL).</summary>
public sealed record SchemaCandidate(string SchemaName, string DocumentType, bool BuiltIn, decimal Score);

/// <summary>Why the chosen schema needs a person (ST-SCHSEL). Stored by number: do not renumber.</summary>
public enum SchemaReviewReason
{
    /// <summary>The score is below the schema's threshold.</summary>
    BelowThreshold = 1,

    /// <summary>A built-in and a user schema are close: the user schema is used.</summary>
    CloseToBuiltIn = 2,

    /// <summary>Two schemas of the same kind are close: a person picks before the review can be approved.</summary>
    PersonPicks = 3,

    /// <summary>A person picked the schema.</summary>
    PickedByPerson = 4
}

/// <summary>Origin of a classification result (FR-4C).</summary>
public enum ClassificationSource
{
    Engine = 0,
    ManualOverride = 1,
    Backfill = 2,

    /// <summary>The tenant's LLM chose the type because the rules were unsure (requirements FR-3).</summary>
    Ai = 3
}

public sealed class DocumentReviewAssignment
{
    public Guid DocumentId { get; set; }

    public string AssignedUserId { get; set; } = string.Empty;

    public DateTimeOffset AssignedDate { get; set; }

    public ReviewStatus ReviewStatus { get; set; } = ReviewStatus.Pending;

    public DateTimeOffset DueDate { get; set; }

    public int Priority { get; set; }
}

public sealed class ReviewField
{
    public string FieldName { get; set; } = string.Empty;

    public string OriginalValue { get; set; } = string.Empty;

    public string CurrentValue { get; set; } = string.Empty;

    public decimal Confidence { get; set; }

    public bool IsModified { get; set; }

    public string ValidationStatus { get; set; } = string.Empty;

    public string ValidationMessage { get; set; } = string.Empty;
}

public sealed class ExtractedField
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public decimal Confidence { get; set; }

    public int? PageNumber { get; set; }

    public string Source { get; set; } = string.Empty;

    public string? LocationMetadata { get; set; }

    public string? ConfidenceSource { get; set; }

    /// <summary>REQ-3: the label as written on the document, kept when schema matching renames the field to its schema path.</summary>
    public string? SourceLabel { get; set; }

    /// <summary>REQ-3: groups the cells of one grid table on the document, so its headers are matched only to one schema table's columns.</summary>
    public string? TableId { get; set; }

    /// <summary>Groups the label/value pairs read from the rows of one two-column table, so that table can be placed as a schema table's rows when its first row names that table's columns.</summary>
    public string? KeyValueTableId { get; set; }

    /// <summary>For a pair read from a table row: the location of the label's own cell and of the value's own cell, each narrowed to its words, so a placed table row highlights each cell on its own.</summary>
    public string? LabelLocationMetadata { get; set; }

    public string? ValueLocationMetadata { get; set; }
}

public sealed class AuditEntry
{
    public AuditEntry()
    {
        Id = Guid.NewGuid();
    }

    public AuditEntry(Guid documentId, string action, string? actor = null, string? correlationId = null)
        : this()
    {
        DocumentId = documentId;
        Action = action;
        Actor = actor;
        CorrelationId = correlationId;
        CreatedAtUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? Actor { get; set; }

    public string? CorrelationId { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);
}

public sealed class TenantContext
{
    public Guid TenantId { get; set; }

    public string TenantCode { get; set; } = string.Empty;

    public string TenantName { get; set; } = string.Empty;
}

public sealed class UserContext
{
    public Guid UserId { get; set; }

    public string? Email { get; set; }

    public string? DisplayName { get; set; }
}

public interface IDocumentRepository
{
    Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default);

    /// <summary>Removes the document permanently. False when it did not exist. Stores that cannot delete keep the default, which throws.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document store cannot delete documents.");

    /// <summary>True when at least one document was processed with the named schema. A store that can ask the question directly overrides this.</summary>
    async Task<bool> AnyForSchemaAsync(string schemaName, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(cancellationToken)).Any(document => string.Equals(document.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Counts of documents by status and by processing stage, for the dashboards. A store that can count itself (the database) overrides this
    /// so a dashboard does not have to load every document; the default counts in memory.
    /// </summary>
    async Task<DocumentCounts> CountAsync(CancellationToken cancellationToken = default) => DocumentCounts.Of(await GetAllAsync(cancellationToken));

    /// <summary>The most recently uploaded documents, newest first.</summary>
    async Task<IReadOnlyCollection<DocumentContext>> GetRecentAsync(int limit, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(cancellationToken)).OrderByDescending(document => document.UploadedAtUtc).Take(Math.Max(limit, 0)).ToArray();
}

/// <summary>How many documents are in each status and each processing stage.</summary>
public sealed record DocumentCounts(IReadOnlyDictionary<DocumentStatus, int> ByStatus, IReadOnlyDictionary<ProcessingStage, int> ByStage)
{
    public int Total => ByStatus.Values.Sum();

    public static DocumentCounts Of(IReadOnlyCollection<DocumentContext> documents) => new(
        documents.GroupBy(document => document.Status).ToDictionary(group => group.Key, group => group.Count()),
        documents.GroupBy(document => document.CurrentStage).ToDictionary(group => group.Key, group => group.Count()));

    public int Status(DocumentStatus status) => ByStatus.TryGetValue(status, out var count) ? count : 0;

    public int Stage(ProcessingStage stage) => ByStage.TryGetValue(stage, out var count) ? count : 0;
}

public interface IOcrProvider
{
    /// <exception cref="OcrUnavailableException">OCR cannot run for this document (unsupported content or missing engine data). No result is invented.</exception>
    Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default);
}

/// <summary>Raised when OCR cannot run or cannot read the document. It is never turned into an empty or invented result (IDP-EX-002).</summary>
public class OcrUnavailableException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>Raised when the document already contains its text, so OCR has nothing to do. This is not a problem and is never logged as an error.</summary>
public sealed class OcrNotNeededException(string message) : OcrUnavailableException(message);

public interface IExtractionProvider
{
    Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default);
}

public interface IExtractionStorageService
{
    Task<DocumentExtraction> SaveExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default);

    Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default);

    Task<DocumentExtraction?> GetExtractionByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default);
}

public sealed record DocumentStorageResult
{
    public Guid DocumentId { get; init; }

    public string StoragePath { get; init; } = string.Empty;

    public string ContentType { get; init; } = string.Empty;

    public long FileSize { get; init; }

    public string FileHash { get; init; } = string.Empty;

    public DateTimeOffset UploadedAtUtc { get; init; }
}

public interface IDocumentStorageService
{
    Task<DocumentStorageResult> SaveAsync(Guid documentId, string fileName, string contentType, Stream content, CancellationToken cancellationToken = default);

    Task<Stream?> OpenReadAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<bool> FileExistsAsync(Guid documentId, CancellationToken cancellationToken = default);
}

public interface IDocumentExtractionRepository
{
    Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default);

    Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default);

    Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default);

    Task<DocumentExtractionField?> GetFieldAsync(Guid extractionId, Guid fieldId, CancellationToken cancellationToken = default);

    Task<DocumentExtractionField?> UpdateValidationStatusAsync(Guid extractionId, Guid fieldId, string validationStatus, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Removes every extraction (and its fields) of the document. Returns how many were removed. Stores that cannot delete keep the default, which throws.</summary>
    Task<int> DeleteByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This extraction store cannot delete extractions.");
}