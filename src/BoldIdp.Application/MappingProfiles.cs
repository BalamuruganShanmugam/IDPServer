using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Application.Documents;
using BoldIdp.SharedKernel;
using System.Text.Json;

namespace BoldIdp.Application.MappingProfiles;

public static class DocumentMappingProfile
{
    public static DocumentSummaryDto ToSummaryDto(DocumentContext document) => new()
    {
        DocumentId = document.Id,
        TenantId = document.TenantId,
        FileName = document.DisplayFileName,
        DocumentType = PersistedText(document.DocumentType),
        ClassificationConfidence = document.ClassificationConfidence,
        Schema = PersistedText(document.SchemaName),
        SchemaName = PersistedText(document.SchemaName),
        SchemaVersion = PersistedText(document.SchemaVersion),
        DocumentStatus = document.Status.ToString(),
        CurrentStage = document.CurrentStage.ToString(),
        Progress = document.Progress,
        Confidence = CalculateConfidence(document),
        CreatedBy = document.CreatedBy,
        UploadedAtUtc = document.UploadedAtUtc
    };

    public static DocumentRepositoryDto ToRepositoryDto(DocumentContext document) => new()
    {
        DocumentId = document.Id,
        TenantId = document.TenantId,
        DocumentName = document.DisplayFileName,
        FileName = document.DisplayFileName,
        OriginalFileName = document.OriginalFileName,
        DisplayFileName = document.DisplayFileName,
        DocumentType = PersistedText(document.DocumentType),
        ClassificationConfidence = document.ClassificationConfidence,
        Schema = PersistedText(document.SchemaName),
        SchemaName = PersistedText(document.SchemaName),
        SchemaVersion = PersistedText(document.SchemaVersion),
        BusinessStatus = ResolveBusinessStatus(document),
        Source = ResolveSourceSystem(document),
        ReceivedAt = document.UploadedAtUtc,
        Version = document.Version,
        DocumentStatus = document.Status.ToString(),
        CurrentStage = document.CurrentStage.ToString(),
        Progress = document.Progress,
        Confidence = CalculateConfidence(document),
        CreatedBy = document.CreatedBy,
        CreatedAt = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
        UploadedAtUtc = document.UploadedAtUtc,
        PageCount = ResolvePageCount(null, document.ExtractionResult),
        UploadedBy = document.CreatedBy,
        UpdatedAt = document.UpdatedAtUtc.UtcDateTime,
        ExtractionVersion = ResolveExtractionVersion(document.ExtractionResult),
        ReviewRequired = ResolveBusinessStatus(document) == "NeedsReview",
        AutoApproved = document.AuditTrail.Any(a => a.Action == HistoryEventTypes.AutoApproved),
        FailureReason = document.Status == DocumentStatus.Failed ? ResolveFailureReason(document) : null,
        FailureDescription = BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(document)?.Description,
        FailureNextStep = BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(document)?.NextStep,
        CanReprocess = BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(document) is null
    };

    public static DocumentStatusDto ToStatusDto(DocumentContext document) => new()
    {
        DocumentId = document.Id,
        DocumentName = document.DisplayFileName,
        DocumentType = PersistedText(document.DocumentType)!,
        DocumentStatus = ResolveStatusLabel(document.Status),
        CurrentStage = document.CurrentStage.ToString(),
        Progress = document.Progress,
        Confidence = CalculateConfidence(document),
        StartTime = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
        LastUpdated = document.UpdatedAtUtc.UtcDateTime,
        DurationLabel = FormatDuration(document.UploadedAtUtc, document.UpdatedAtUtc),
        Messages = Array.Empty<string>()
    };

    public static BoldIdp.Application.DTOs.DocumentLifecycleDto ToDocumentLifecycleDto(DocumentContext document) => new()
    {
        DocumentId = document.Id,
        Status = ResolveStatusLabel(document.Status),
        CurrentStage = document.CurrentStage.ToString(),
        Progress = document.Progress,
        LastUpdatedUtc = document.UpdatedAtUtc
    };

    public static DocumentClassificationDto ToClassificationDto(DocumentContext document)
    {
        var result = document.ClassificationResult;
        var documentType = ResolveClassificationDocumentType(document);
        var confidence = ResolveClassificationConfidence(document);
        var candidateClasses = ResolveCandidateClassificationTypes(document).ToList();
        var classificationStatus = result?.ClassificationStatus;

        return new DocumentClassificationDto
        {
            DocumentId = document.Id,
            DocumentName = document.DisplayFileName,
            DocumentType = documentType,
            Confidence = (double)confidence,
            ClassificationModel = ResolveClassificationModel(document),
            ClassificationVersion = ResolveClassificationVersion(document),
            ClassificationStatus = string.IsNullOrWhiteSpace(classificationStatus)
                ? ResolveClassificationStatus(document)
                : classificationStatus,
            ClassifiedAt = (result?.ClassifiedAtUtc ?? document.UpdatedAtUtc).UtcDateTime,
            AllowOverride = result?.AllowOverride ?? true,
            CandidateClasses = candidateClasses
        };
    }

    /// <param name="visibleFieldIds">When given, only these extracted fields are shown (the review's schema scope); an empty set shows none.</param>
    public static DocumentExtractionDto ToExtractionDto(DocumentContext document, DocumentExtraction? extraction = null, IReadOnlySet<Guid>? visibleFieldIds = null)
    {
        var result = document.ExtractionResult;
        var fields = extraction is not null
            ? MapPersistedFields(extraction)
            : MapExtractedFields(result);
        if (visibleFieldIds is not null)
            fields = fields.Where(f => visibleFieldIds.Contains(f.FieldId)).ToList();
        var overallConfidence = extraction is not null
            ? Math.Round((double)extraction.OverallConfidence, 1)
            : ResolveOverallConfidence(result, fields);
        var totalFields = fields.Count;
        var highConfidenceFields = fields.Count(field => field.Confidence >= 90d);
        var mediumConfidenceFields = fields.Count(field => field.Confidence >= 75d && field.Confidence < 90d);
        var lowConfidenceFields = fields.Count(field => field.Confidence < 75d);
        var extractedAtUtc = extraction?.ExtractedAtUtc ?? result?.ProcessedAtUtc ?? document.UploadedAtUtc;

        return new DocumentExtractionDto
        {
            DocumentId = document.Id,
            DocumentName = document.DisplayFileName,
            DocumentType = PersistedText(document.DocumentType),
            ClassificationConfidence = document.ClassificationConfidence,
            SchemaName = PersistedText(document.SchemaName),
            SchemaVersion = PersistedText(document.SchemaVersion),
            DocumentStatus = ResolveStatusLabel(document.Status),
            CurrentStage = document.CurrentStage.ToString(),
            Progress = document.Progress,
            OverallConfidence = overallConfidence,
            ExtractedAt = extractedAtUtc.UtcDateTime,
            ExtractedAtUtc = extractedAtUtc.UtcDateTime,
            ExtractionEngine = extraction is not null ? extraction.ExtractionEngine : ResolveExtractionEngine(result),
            ExtractionVersion = extraction is not null ? extraction.ExtractionVersion : ResolveExtractionVersion(result),
            TotalFields = totalFields,
            HighConfidenceFields = highConfidenceFields,
            MediumConfidenceFields = mediumConfidenceFields,
            LowConfidenceFields = lowConfidenceFields,
            Fields = fields
        };
    }

    public static DocumentViewerMetadataDto ToViewerMetadataDto(DocumentContext document, bool canDownload)
    {
        var accessMode = canDownload ? "Interactive" : "ReadOnly";
        var viewerUrl = BuildFileUrl(document.Id);

        return new DocumentViewerMetadataDto
        {
            DocumentId = document.Id,
            TenantId = document.TenantId,
            DocumentName = document.DisplayFileName,
            OriginalFileName = document.OriginalFileName,
            DisplayFileName = document.DisplayFileName,
            DocumentType = PersistedText(document.DocumentType),
            ClassificationConfidence = document.ClassificationConfidence,
            SchemaName = PersistedText(document.SchemaName),
            SchemaVersion = PersistedText(document.SchemaVersion),
            DocumentStatus = ResolveStatusLabel(document.Status),
            CurrentStage = document.CurrentStage.ToString(),
            Progress = document.Progress,
            ContentType = document.ContentType,
            ContentLength = document.ContentLength,
            Version = document.Version,
            CreatedBy = document.CreatedBy,
            CreatedAt = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
            UploadedAtUtc = document.UploadedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            CanOpen = document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath),
            CanDownload = canDownload && (document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath)),
            ViewerUrl = viewerUrl,
            ViewerDocumentUrl = BuildFileUrl(document.Id),
            IsConvertedToPdf = BoldIdp.Application.Abstractions.Viewer.ViewerPdfContent.RequiresConversion(document.ContentType),
            DownloadUrl = BuildDownloadUrl(document.Id),
            AccessMode = accessMode,
            AvailableActions = BuildAvailableViewerActions(document, canDownload)
        };
    }

    public static IReadOnlyCollection<DocumentViewerHighlightDto> ToViewerHighlights(DocumentContext document)
    {
        var fields = MapExtractedFields(document.ExtractionResult);
        return fields
            .Select(field => new DocumentViewerHighlightDto
            {
                FieldName = field.FieldName,
                FieldValue = field.FieldValue,
                PageNumber = field.PageNumber,
                Confidence = field.Confidence,
                HighlightClass = ResolveHighlightClass(field.Confidence),
                BoundingBoxReference = field.BoundingBoxReference,
                Source = field.Source,
                Metadata = field.Metadata
            })
            .ToArray();
    }

    public static DocumentViewerWorkspaceDto ToViewerWorkspaceDto(DocumentContext document, bool canDownload)
    {
        var highlights = ToViewerHighlights(document);
        var metadata = ToViewerMetadataDto(document, canDownload);
        var summary = new DocumentViewerWorkspaceSummaryDto
        {
            DocumentId = document.Id,
            DocumentStatus = metadata.DocumentStatus,
            CurrentStage = metadata.CurrentStage,
            Progress = metadata.Progress,
            OverallConfidence = highlights.Count == 0 ? 0d : Math.Round(highlights.Average(field => field.Confidence), 1),
            HighlightCount = highlights.Count,
            HighConfidenceHighlights = highlights.Count(field => field.Confidence >= 90d),
            MediumConfidenceHighlights = highlights.Count(field => field.Confidence >= 75d && field.Confidence < 90d),
            LowConfidenceHighlights = highlights.Count(field => field.Confidence < 75d),
            HasContent = metadata.CanOpen
        };

        return new DocumentViewerWorkspaceDto
        {
            Metadata = metadata,
            Summary = summary,
            Highlights = highlights,
            AvailableActions = metadata.AvailableActions
        };
    }

    public static DocumentReviewWorkspaceDto ToReviewWorkspaceDto(DocumentContext document, DocumentExtraction? extraction, ReviewWorkspaceAccessContext accessContext)
    {
        return new DocumentReviewWorkspaceDto
        {
            Document = ToDocumentSummaryDto(document),
            Lifecycle = ToLifecycleDto(document),
            Classification = ToClassificationSummaryDto(document),
            Extraction = ToExtractionSummaryDto(document, extraction),
            Viewer = ToViewerContextDto(document, extraction, accessContext.CanDownload),
            Review = ToReviewContextDto(document),
            Permissions = ToPermissionDto(accessContext)
        };
    }

    public static DocumentReviewWorkspaceDto ToReviewWorkspaceDto(DocumentContext document, bool canDownload)
    {
        var accessContext = new ReviewWorkspaceAccessContext(null, null, true, canDownload, true, true, true, true);
        return ToReviewWorkspaceDto(document, null, accessContext);
    }

    public static DocumentSummaryDto ToDocumentSummaryDto(DocumentContext document) => new()
    {
        DocumentId = document.Id,
        TenantId = document.TenantId,
        FileName = document.DisplayFileName,
        DocumentName = document.DisplayFileName,
        DocumentType = PersistedText(document.DocumentType),
        ClassificationConfidence = document.ClassificationConfidence,
        SchemaName = PersistedText(document.SchemaName),
        SchemaVersion = PersistedText(document.SchemaVersion),
        DocumentStatus = ResolveStatusLabel(document.Status),
        CurrentStage = document.CurrentStage.ToString(),
        Progress = document.Progress,
        Confidence = CalculateConfidence(document),
        FileSize = document.ContentLength,
        CreatedBy = document.CreatedBy,
        CreatedAt = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
        Source = ResolveSourceSystem(document),
        UploadedAtUtc = document.UploadedAtUtc
    };

    public static LifecycleDto ToLifecycleDto(DocumentContext document) => new()
    {
        DocumentStatus = ToDocumentLifecycleDto(document).Status,
        CurrentStage = ToDocumentLifecycleDto(document).CurrentStage,
        BusinessStatus = ResolveBusinessStatus(document),
        Progress = ToDocumentLifecycleDto(document).Progress,
        LastUpdated = ToDocumentLifecycleDto(document).LastUpdatedUtc
    };

    public static ClassificationSummaryDto ToClassificationSummaryDto(DocumentContext document) => new()
    {
        DocumentType = PersistedText(document.DocumentType),
        ClassificationConfidence = document.ClassificationConfidence,
        SchemaName = PersistedText(document.SchemaName),
        SchemaVersion = PersistedText(document.SchemaVersion),
        Confidence = (double)(document.ClassificationConfidence ?? 0m),
        ModelName = ResolveClassificationModel(document),
        ClassifiedAt = (document.ClassificationResult?.ClassifiedAtUtc ?? document.UpdatedAtUtc)
    };

    public static ExtractionSummaryDto ToExtractionSummaryDto(DocumentContext document, DocumentExtraction? extraction = null)
    {
        var fields = extraction is not null
            ? MapPersistedFields(extraction)
            : MapExtractedFields(document.ExtractionResult);

        return new ExtractionSummaryDto
        {
            OverallConfidence = extraction is not null
                ? Math.Round((double)extraction.OverallConfidence, 1)
                : Convert.ToDouble(ResolveExtractionConfidence(document)),
            HighConfidenceFields = fields.Count(field => field.Confidence >= 90d),
            MediumConfidenceFields = fields.Count(field => field.Confidence >= 75d && field.Confidence < 90d),
            LowConfidenceFields = fields.Count(field => field.Confidence < 75d),
            FieldCount = fields.Count,
            ExtractedAtUtc = (extraction?.ExtractedAtUtc ?? document.ExtractionResult?.ProcessedAtUtc ?? document.UploadedAtUtc),
            ExtractionEngine = extraction is not null ? extraction.ExtractionEngine : ResolveExtractionEngine(document.ExtractionResult),
            ExtractionVersion = extraction is not null ? extraction.ExtractionVersion : ResolveExtractionVersion(document.ExtractionResult),
            Fields = fields
        };
    }

    public static ViewerContextDto ToViewerContextDto(DocumentContext document, DocumentExtraction? extraction, bool canDownload) => new()
    {
        DocumentUrl = BuildContentInfoUrl(document.Id),
        ViewerUrl = BuildFileUrl(document.Id),
        DocumentAvailable = document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath),
        PageCount = ResolvePageCount(extraction, document.ExtractionResult),
        HighlightSupported = (extraction?.Fields.Count ?? document.ExtractionResult?.DetailedFields.Count ?? 0) > 0,
        CanDownload = canDownload && (document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath)),
        CanPrint = canDownload && (document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath))
    };

    public static DocumentContentInfoDto ToContentInfoDto(DocumentContext document, bool canDownload) => new()
    {
        DocumentId = document.Id,
        DocumentName = document.DisplayFileName,
        ContentType = string.IsNullOrWhiteSpace(document.ContentType) ? "application/octet-stream" : document.ContentType,
        ViewerUrl = BuildFileUrl(document.Id),
        DocumentAvailable = document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath),
        CanDownload = canDownload && (document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath))
    };

    public static ReviewContextDto ToReviewContextDto(DocumentContext document) => new()
    {
        ReviewStatus = document.ReviewAssignment?.ReviewStatus.ToString() ?? "Pending",
        AssignedTo = document.ReviewAssignment?.AssignedUserId ?? document.CreatedBy,
        AssignedAt = document.ReviewAssignment?.AssignedDate,
        RequiresReview = ResolveBusinessStatus(document) == "NeedsReview",
        ModifiedFieldCount = document.ReviewFields.Count(field => field.IsModified),
        ReviewStartedAt = document.ReviewStartedAtUtc
    };

    public static PermissionDto ToPermissionDto(ReviewWorkspaceAccessContext accessContext) => new()
    {
        CanView = accessContext.CanView,
        CanDownload = accessContext.CanDownload,
        CanReview = accessContext.CanReview,
        CanApprove = accessContext.CanApprove,
        CanReject = accessContext.CanReject,
        CanEditFields = accessContext.CanEditFields
    };

    public static DocumentInboxItemDto ToInboxItemDto(DocumentContext document)
    {
        var assignment = document.ReviewAssignment;

        return new DocumentInboxItemDto
        {
            DocumentId = document.Id,
            TenantId = document.TenantId,
            FileName = document.DisplayFileName,
            OriginalFileName = document.OriginalFileName,
            DisplayFileName = document.DisplayFileName,
            DocumentType = PersistedText(document.DocumentType),
            ClassificationConfidence = document.ClassificationConfidence,
            Schema = PersistedText(document.SchemaName),
            SchemaName = PersistedText(document.SchemaName),
            SchemaVersion = PersistedText(document.SchemaVersion),
            BusinessStatus = ResolveBusinessStatus(document),
            DocumentStatus = ResolveStatusLabel(document.Status),
            CurrentStage = document.CurrentStage.ToString(),
            Progress = document.Progress,
            ExtractionConfidence = CalculateConfidence(document),
            SourceSystem = ResolveSourceSystem(document),
            AssignedTo = assignment?.AssignedUserId ?? document.CreatedBy,
            RequiresReview = ResolveBusinessStatus(document) == "NeedsReview",
            ExtractionEngine = ResolveExtractionEngine(document.ExtractionResult),
            ExtractionVersion = ResolveExtractionVersion(document.ExtractionResult),
            ReviewStatus = assignment?.ReviewStatus.ToString() ?? "Pending",
            CreatedAt = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
            UploadedAtUtc = document.UploadedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            AssignedAtUtc = assignment?.AssignedDate,
            DueDateUtc = assignment?.DueDate,
            Priority = assignment?.Priority ?? 0,
            FailureReason = document.Status == DocumentStatus.Failed ? ResolveFailureReason(document) : null,
        };
    }

    /// <summary>The newest Error-category history entry: its message when recorded, otherwise its label.</summary>
    private static string? ResolveFailureReason(DocumentContext document)
    {
        if (BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(document) is { } fileReason)
        {
            // A file-level failure records a business text, which can say more than the reason itself ("all pages are blank").
            return document.AuditTrail.Where(a => a.Metadata.ContainsKey(DocumentFailureReasons.MetadataKey)).OrderByDescending(a => a.CreatedAtUtc)
                .Select(a => a.Metadata.GetValueOrDefault(HistoryEventTypes.ErrorMetadata.Message)).FirstOrDefault() is { Length: > 0 } text ? text : fileReason.Text;
        }

        var entry = document.AuditTrail
            .Select(a => (Entry: a, Action: a.Action.Split(':', 2)[0]))
            .Where(a => HistoryEventTypes.Catalogue.TryGetValue(a.Action, out var definition) && definition.Category == HistoryCategories.Error)
            .OrderByDescending(a => a.Entry.CreatedAtUtc)
            .FirstOrDefault();
        if (entry.Entry is null)
        {
            return null;
        }

        if (entry.Entry.Metadata.TryGetValue(HistoryEventTypes.ErrorMetadata.Message, out var message) && !string.IsNullOrWhiteSpace(message))
        {
            return message;
        }

        var colon = entry.Entry.Action.IndexOf(':');
        return colon > 0 ? entry.Entry.Action[(colon + 1)..] : HistoryEventTypes.Catalogue[entry.Action].Label;
    }

    public static DocumentAssignmentDto ToAssignmentDto(DocumentContext document)
    {
        var assignment = document.ReviewAssignment;

        return new DocumentAssignmentDto
        {
            AssignedTo = assignment?.AssignedUserId ?? document.CreatedBy,
            AssignedAtUtc = assignment?.AssignedDate ?? default,
            DueDateUtc = assignment?.DueDate ?? default,
            Priority = assignment?.Priority ?? 0,
            ReviewStatus = assignment?.ReviewStatus.ToString() ?? "Pending"
        };
    }

    public static DocumentReviewDto ToReviewDto(DocumentContext document)
    {
        var fields = document.ReviewFields.Any()
            ? document.ReviewFields.Select(ToReviewFieldDto).ToList()
            : BuildReviewFields(document);

        return new DocumentReviewDto
        {
            DocumentId = document.Id.ToString(),
            DocumentName = document.DisplayFileName,
            DocumentType = PersistedText(document.DocumentType)!,
            SchemaName = PersistedText(document.SchemaName),
            SchemaVersion = PersistedText(document.SchemaVersion),
            DocumentStatus = ResolveStatusLabel(document.Status),
            CurrentStage = document.CurrentStage.ToString(),
            Progress = document.Progress,
            ClassificationConfidence = (double)ResolveClassificationConfidence(document),
            ExtractionConfidence = ResolveExtractionConfidence(document),
            ReviewStatus = document.ReviewAssignment?.ReviewStatus.ToString() ?? "Pending",
            CreatedAt = DateTime.SpecifyKind(document.CreatedAt, DateTimeKind.Utc),
            LastUpdated = document.UpdatedAtUtc.UtcDateTime,
            Fields = fields
        };
    }

    public static OcrResultResponse ToOcrResponse(OcrResult ocrResult) => new()
    {
        DocumentId = ocrResult.DocumentId,
        ProviderName = ocrResult.ProviderName,
        RawText = ocrResult.RawText,
        ConfidenceScore = ocrResult.ConfidenceScore,
        ProcessedAtUtc = ocrResult.ProcessedAtUtc
    };

    public static ExtractionResultResponse ToExtractionResponse(ExtractionResult extractionResult) => new()
    {
        DocumentId = extractionResult.DocumentId,
        ProviderName = extractionResult.ProviderName,
        Fields = MapExtractedFields(extractionResult).ToArray(),
        RawJson = extractionResult.RawJson,
        ProcessedAtUtc = extractionResult.ProcessedAtUtc
    };

    public static UploadDocumentResponse ToUploadResponse(DocumentContext document)
    {
        return new UploadDocumentResponse
        {
            DocumentId = document.Id,
            DocumentStatus = document.Status.ToString(),
            CurrentStage = document.CurrentStage.ToString(),
            Progress = document.Progress,
            Message = "Document uploaded and registered successfully."
        };
    }

    public static int CalculateProgress(ProcessingStage stage)
    {
        return stage switch
        {
            ProcessingStage.Registered => 5,
            ProcessingStage.Queued => 10,
            ProcessingStage.OCRProcessing => 25,
            ProcessingStage.OCRCompleted => 35,
            ProcessingStage.ClassificationProcessing => 50,
            ProcessingStage.ClassificationCompleted => 60,
            ProcessingStage.ExtractionProcessing => 75,
            ProcessingStage.ExtractionCompleted => 85,
            ProcessingStage.ValidationRequired => 90,
            ProcessingStage.InReview => 90,
            ProcessingStage.Rejected => 80,
            ProcessingStage.ReprocessRequired => 75,
            ProcessingStage.Approved => 95,
            ProcessingStage.Completed => 100,
            _ => 0
        };
    }

    private static string ResolveStatusLabel(DocumentStatus status)
    {
        return status switch
        {
            DocumentStatus.Uploaded => "Uploaded",
            DocumentStatus.Processing => "Processing",
            DocumentStatus.ReviewRequired => "ReviewRequired",
            DocumentStatus.Completed => "Completed",
            DocumentStatus.Failed => "Failed",
            DocumentStatus.Ready => "Ready",
            DocumentStatus.Archived => "Archived",
            DocumentStatus.Rejected => "Rejected",
            _ => status.ToString()
        };
    }

    // S-00DS: Document.Status is the only lifecycle source; CurrentStage is progress detail and never decides the status.
    internal static string ResolveBusinessStatus(DocumentContext document) => document.Status switch
    {
        DocumentStatus.Completed => "Completed",
        DocumentStatus.Failed => "Failed",
        DocumentStatus.ReviewRequired => "NeedsReview",
        DocumentStatus.Ready => "Ready",
        DocumentStatus.Archived => "Archived",
        DocumentStatus.Rejected => "Rejected",
        _ => "Processing"
    };

    private static double CalculateConfidence(DocumentContext document)
    {
        if (document.ExtractionResult is { DetailedFields.Count: > 0 })
        {
            return (double)(OverallFromFields(document.ExtractionResult) * 100m);
        }

        if (document.OcrResult is not null)
        {
            return Math.Round((double)(document.OcrResult.ConfidenceScore * 100m), 0);
        }

        return 0d;
    }

    private static string ResolveSourceSystem(DocumentContext document)
    {
        return string.IsNullOrWhiteSpace(document.SourceSystem)
            ? "Upload"
            : document.SourceSystem;
    }

    // Read path: returns the persisted value only (FR-5). Unclassified or legacy documents yield an empty string until backfill.
    /// <summary>Repository projections expose persisted text as-is; blank means "not assigned yet" and is returned as null (S005R FR-12).</summary>
    private static string? PersistedText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string ResolveDocumentType(DocumentContext document) => document.DocumentType ?? string.Empty;

    internal static string ResolveClassificationDocumentType(DocumentContext document) => ResolveDocumentType(document);

    internal static decimal ResolveClassificationConfidence(DocumentContext document)
    {
        return document.ClassificationConfidence ?? 0m;
    }

    internal static string ResolveClassificationModel(DocumentContext document)
    {
        return document.ClassificationResult?.ClassificationModel ?? "Bold-IDP-Classifier";
    }

    internal static string ResolveClassificationVersion(DocumentContext document)
    {
        return document.ClassificationResult?.ClassificationVersion ?? "1.0";
    }

    internal static string ResolveClassificationStatus(DocumentContext document)
    {
        return document.ClassificationResult?.ClassificationStatus
            ?? (document.CurrentStage >= ProcessingStage.ClassificationCompleted ? "Completed" : "Processing");
    }

    internal static IEnumerable<string> ResolveCandidateClassificationTypes(DocumentContext document)
    {
        var primary = ResolveClassificationDocumentType(document);
        var candidates = new List<string>();
        if (primary.Length > 0)
        {
            candidates.Add(primary);
        }

        if (document.SourceDocumentType is { Length: > 0 } sourceDocumentType && !candidates.Contains(sourceDocumentType, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(sourceDocumentType);
        }

        foreach (var fallback in GetClassificationFallbackTypes(primary))
        {
            if (!candidates.Contains(fallback, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(fallback);
            }
        }

        return candidates;
    }

    private static List<ExtractedFieldDto> MapExtractedFields(ExtractionResult? extractionResult)
    {
        if (extractionResult is null)
        {
            return [];
        }

        if (extractionResult.DetailedFields.Any())
        {
            return extractionResult.DetailedFields.Select(field => MapDetailedExtractedField(field, extractionResult.ProviderName)).ToList();
        }

        return extractionResult.Fields
            .OrderBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .Select(field => new ExtractedFieldDto
            {
                FieldId = Guid.NewGuid(),
                FieldName = field.Key,
                FieldValue = field.Value,
                Confidence = 0d,
                PageNumber = 0,
                Source = extractionResult.ProviderName,
                ValidationStatus = "PendingReview",
                BoundingBoxReference = string.Empty,
                LocationMetadata = null,
                Metadata = BuildFieldMetadata(field.Key, field.Value, extractionResult.ProviderName, 0, "PendingReview", string.Empty, string.Empty)
            })
            .ToList();
    }

    private static List<ExtractedFieldDto> MapPersistedFields(DocumentExtraction extraction)
    {
        return extraction.Fields
            .OrderBy(field => field.FieldName, StringComparer.OrdinalIgnoreCase)
            .Select(field => new ExtractedFieldDto
            {
                FieldId = field.Id,
                FieldName = field.FieldName,
                FieldValue = field.FieldValue,
                Confidence = Math.Round((double)field.Confidence, 1),
                PageNumber = field.PageNumber ?? 0,
                Source = field.Source,
                ValidationStatus = field.ValidationStatus,
                BoundingBoxReference = field.LocationMetadata ?? string.Empty,
                LocationMetadata = ParseLocationMetadata(field.LocationMetadata),
                Metadata = BuildFieldMetadata(field.FieldName, field.FieldValue, field.Source, field.PageNumber ?? 0, field.ValidationStatus, field.LocationMetadata ?? string.Empty, field.ConfidenceSource ?? string.Empty)
            })
            .ToList();
    }

    private static List<ReviewFieldDto> BuildReviewFields(DocumentContext document)
    {
        var result = document.ExtractionResult;
        if (result is null)
        {
            return [];
        }

        if (document.ReviewFields.Count > 0)
        {
            return document.ReviewFields.Select(ToReviewFieldDto).ToList();
        }

        var fields = MapExtractedFields(result);
        return fields.Select(field => new ReviewFieldDto
        {
            FieldName = field.FieldName,
            OriginalValue = field.FieldValue,
            CurrentValue = field.FieldValue,
            Confidence = field.Confidence,
            IsModified = false,
            ValidationStatus = field.ValidationStatus,
            ValidationMessage = "Awaiting review"
        }).ToList();
    }

    internal static List<ReviewField> BuildReviewFieldEntities(DocumentContext document)
    {
        if (document.ReviewFields.Count > 0)
        {
            return document.ReviewFields;
        }

        var result = document.ExtractionResult;
        if (result is null)
        {
            return [];
        }

        return MapExtractedFields(result).Select(field => new ReviewField
        {
            FieldName = field.FieldName,
            OriginalValue = field.FieldValue,
            CurrentValue = field.FieldValue,
            Confidence = (decimal)field.Confidence,
            IsModified = false,
            ValidationStatus = field.ValidationStatus,
            ValidationMessage = "Awaiting review"
        }).ToList();
    }

    internal static ReviewFieldDto ToReviewFieldDto(ReviewField field) => new()
    {
        FieldName = field.FieldName,
        OriginalValue = field.OriginalValue,
        CurrentValue = field.CurrentValue,
        Confidence = (double)field.Confidence,
        IsModified = field.IsModified,
        ValidationStatus = field.ValidationStatus,
        ValidationMessage = field.ValidationMessage
    };

    internal static decimal ResolveExtractionConfidence(DocumentContext document)
    {
        if (document.ExtractionResult is { DetailedFields.Count: > 0 })
        {
            return OverallFromFields(document.ExtractionResult) * 100m;
        }

        return document.ExtractionResult is { OverallConfidence: > 0 }
            ? Math.Round(document.ExtractionResult.OverallConfidence, 1)
            : 0m;
    }

    // One shared model with Review: business fields with a value, normalized, two decimals (0-1).
    internal static decimal OverallFromFields(ExtractionResult result) =>
        ConfidenceCalculator.Overall(result.DetailedFields.Select(f => ((string?)f.Name, (string?)f.Value, f.Confidence)));

    private static string ResolveHighlightClass(double confidence)
    {
        if (confidence >= 90d)
        {
            return "HighConfidence";
        }

        if (confidence >= 75d)
        {
            return "MediumConfidence";
        }

        return "LowConfidence";
    }

    private static IReadOnlyCollection<string> BuildAvailableViewerActions(DocumentContext document, bool canDownload)
    {
        var actions = new List<string> { "Open" };
        // The bytes are only in memory while the document is processed; afterwards the file is served from storage.
        var hasContent = document.ContentBytes.Length > 0 || !string.IsNullOrWhiteSpace(document.StoragePath);

        if (hasContent)
        {
            actions.Add("View");
        }

        if (canDownload && hasContent)
        {
            actions.Add("Download");
        }

        actions.Add("NavigateExtraction");
        return actions;
    }

    private static string BuildViewerUrl(Guid documentId)
    {
        return $"/api/v1/documents/{documentId}/content";
    }

    private static string BuildContentInfoUrl(Guid documentId)
    {
        return $"/api/v1/documents/{documentId}/content";
    }

    private static string BuildFileUrl(Guid documentId)
    {
        return $"/api/v1/documents/{documentId}/file";
    }

    private static string BuildDownloadUrl(Guid documentId)
    {
        return $"/api/v1/documents/{documentId}/file?download=true";
    }

    private static ExtractedFieldDto MapDetailedExtractedField(ExtractedField field, string providerName)
    {
        var confidence = Math.Round((double)(field.Confidence * 100m), 1);
        var pageNumber = field.PageNumber ?? 0;
        var validationStatus = ResolveValidationStatus(confidence);
        var boundingBoxReference = field.LocationMetadata ?? string.Empty;

        return new ExtractedFieldDto
        {
            FieldId = field.Id,
            FieldName = field.Name,
            FieldValue = field.Value,
            Confidence = confidence,
            PageNumber = pageNumber,
            Source = string.IsNullOrWhiteSpace(field.Source) ? providerName : field.Source,
            ValidationStatus = validationStatus,
            BoundingBoxReference = boundingBoxReference,
            LocationMetadata = ParseLocationMetadata(boundingBoxReference),
            Metadata = BuildFieldMetadata(field.Name, field.Value, string.IsNullOrWhiteSpace(field.Source) ? providerName : field.Source, pageNumber, validationStatus, boundingBoxReference, field.ConfidenceSource ?? string.Empty)
        };
    }

    private static LocationMetadata? ParseLocationMetadata(string? locationMetadata)
    {
        if (string.IsNullOrWhiteSpace(locationMetadata))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LocationMetadata>(locationMetadata);
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveExtractionEngine(ExtractionResult? extractionResult)
    {
        return string.IsNullOrWhiteSpace(extractionResult?.ProviderName)
            ? ExtractionEngineNames.SyncfusionSmartDataExtraction
            : extractionResult!.ProviderName;
    }

    private static string ResolveExtractionVersion(ExtractionResult? extractionResult)
    {
        return ExtractionEngineNames.SyncfusionSmartDataExtractionVersion;
    }

    private static int ResolvePageCount(DocumentExtraction? extraction, ExtractionResult? extractionResult)
    {
        if (extraction is not null)
        {
            return extraction.Fields.Count > 0 ? 1 : 0;
        }

        if (extractionResult is null)
        {
            return 0;
        }

        var pageCount = extractionResult.DetailedFields.Any()
            ? extractionResult.DetailedFields.Max(field => field.PageNumber ?? 0)
            : extractionResult.Fields.Count > 0 ? 1 : 0;

        return pageCount <= 0 ? 1 : pageCount;
    }

    private static string ResolveValidationStatus(double confidence)
    {
        if (confidence >= 90d)
        {
            return "Validated";
        }

        if (confidence >= 75d)
        {
            return "PendingReview";
        }

        return "NeedsReview";
    }

    private static IReadOnlyDictionary<string, string> BuildFieldMetadata(string fieldName, string fieldValue, string source, int pageNumber, string validationStatus, string locationMetadata, string confidenceSource)
    {
        var metadata = new Dictionary<string, string>
        {
            ["fieldName"] = fieldName,
            ["fieldValue"] = fieldValue,
            ["source"] = source,
            ["pageNumber"] = pageNumber.ToString(),
            ["validationStatus"] = validationStatus
        };

        if (!string.IsNullOrWhiteSpace(locationMetadata))
        {
            metadata["locationMetadata"] = locationMetadata;
            metadata["boundingBoxReference"] = locationMetadata;
        }

        if (!string.IsNullOrWhiteSpace(confidenceSource))
        {
            metadata["confidenceSource"] = confidenceSource;
        }

        return metadata;
    }

    private static double ResolveOverallConfidence(ExtractionResult? extractionResult, IReadOnlyCollection<ExtractedFieldDto> fields)
    {
        if (extractionResult is { OverallConfidence: > 0 })
        {
            return Math.Round((double)extractionResult.OverallConfidence, 1);
        }

        return fields.Count == 0 ? 0d : Math.Round(fields.Average(field => field.Confidence), 1);
    }

    private static IEnumerable<string> GetClassificationFallbackTypes(string documentType)
    {
        var defaults = new[] { "Invoice", "Contract", "InsuranceClaim" };
        return defaults.Where(x => !x.Equals(documentType, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
    }

    private static string FormatDuration(DateTimeOffset start, DateTimeOffset lastUpdated)
    {
        var elapsed = lastUpdated - start;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalHours >= 1)
        {
            return $"{(int)elapsed.TotalHours}h";
        }

        if (elapsed.TotalMinutes >= 1)
        {
            return $"{(int)elapsed.TotalMinutes}m";
        }

        return $"{Math.Max(0, (int)Math.Round(elapsed.TotalSeconds))}s";
    }

}
