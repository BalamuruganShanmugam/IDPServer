namespace BoldIdp.Domain;

/// <summary>Server-owned audit categories. Clients never infer a category.</summary>
public static class HistoryCategories
{
    public const string System = "System";
    public const string Workflow = "Workflow";
    public const string Review = "Review";
    public const string UserAction = "UserAction";
    public const string Error = "Error";

    public static readonly IReadOnlyCollection<string> All = [System, Workflow, Review, UserAction, Error];
}

/// <summary>Central catalogue of lifecycle audit event types. Emitters must use these constants, never string literals.</summary>
public static class HistoryEventTypes
{
    public const string DocumentUploaded = nameof(DocumentUploaded);
    public const string DocumentRegistered = nameof(DocumentRegistered);
    public const string ProcessingQueued = nameof(ProcessingQueued);
    public const string ProcessingStarted = nameof(ProcessingStarted);
    public const string ProcessingCompleted = nameof(ProcessingCompleted);
    public const string ProcessingFailed = nameof(ProcessingFailed);
    public const string OcrStarted = nameof(OcrStarted);
    public const string OcrRequested = nameof(OcrRequested);
    public const string OcrCompleted = nameof(OcrCompleted);
    public const string OcrFailed = nameof(OcrFailed);
    public const string OcrNotNeeded = nameof(OcrNotNeeded);
    public const string ClassificationStarted = nameof(ClassificationStarted);
    public const string ClassificationCompleted = nameof(ClassificationCompleted);
    public const string ClassificationFailed = nameof(ClassificationFailed);
    public const string ClassificationOverridden = nameof(ClassificationOverridden);
    public const string SchemaAssigned = nameof(SchemaAssigned);
    public const string DocumentStatusChanged = nameof(DocumentStatusChanged);
    public const string DocumentArchived = nameof(DocumentArchived);
    public const string ExtractionStarted = nameof(ExtractionStarted);
    public const string ExtractionCompleted = nameof(ExtractionCompleted);
    public const string ExtractionFailed = nameof(ExtractionFailed);
    public const string ExtractionFallbackUsed = nameof(ExtractionFallbackUsed);
    public const string ExtractionEmpty = nameof(ExtractionEmpty);
    public const string ValidationFailed = nameof(ValidationFailed);
    public const string WorkflowFailed = nameof(WorkflowFailed);
    public const string ReviewFailed = nameof(ReviewFailed);
    public const string ReviewRequired = nameof(ReviewRequired);
    public const string AutoApproved = nameof(AutoApproved);
    public const string ReviewCreated = nameof(ReviewCreated);
    public const string ReviewAssigned = nameof(ReviewAssigned);
    public const string ReviewReassigned = nameof(ReviewReassigned);
    public const string ReviewStarted = nameof(ReviewStarted);
    public const string DocumentReviewOpened = nameof(DocumentReviewOpened);
    public const string ReviewLocked = nameof(ReviewLocked);
    public const string ReviewUnlocked = nameof(ReviewUnlocked);
    public const string ReviewReleased = nameof(ReviewReleased);
    public const string ReviewDraftSaved = nameof(ReviewDraftSaved);
    public const string ReviewFieldsUpdated = nameof(ReviewFieldsUpdated);
    public const string FieldModified = nameof(FieldModified);
    public const string FieldValidated = nameof(FieldValidated);
    public const string FieldCorrected = nameof(FieldCorrected);
    public const string ReviewCompleted = nameof(ReviewCompleted);
    public const string ReviewApproved = nameof(ReviewApproved);
    public const string ReviewRejected = nameof(ReviewRejected);

    /// <summary>The review was closed because the document's schema changed (not a reviewer decision).</summary>
    public const string ReviewSuperseded = nameof(ReviewSuperseded);

    /// <summary>The document is processed again, for example after its schema changed.</summary>
    public const string ReprocessRequested = nameof(ReprocessRequested);

    /// <summary>After a schema change the saved extraction was matched to the new schema again, without OCR or re-extraction.</summary>
    public const string SchemaRematched = nameof(SchemaRematched);

    /// <summary>A person picked the schema because several fitted almost equally well.</summary>
    public const string SchemaPicked = nameof(SchemaPicked);

    /// <summary>A manual reprocess classified the document again from its saved extraction, without OCR or re-extraction.</summary>
    public const string SavedExtractionReused = nameof(SavedExtractionReused);
    /// <summary>The LLM was asked for fields the rules left empty or unsure. Metadata: provider, model, counts, masking. Never the document text.</summary>
    public const string AiExtractionCompleted = nameof(AiExtractionCompleted);
    /// <summary>The LLM could not be used (timeout, key rejected, bad answer); the rules' result was kept and the document goes to review.</summary>
    public const string AiExtractionFailed = nameof(AiExtractionFailed);
    /// <summary>The LLM was asked for the document type because the rules were unsure. Metadata: provider, model, both types and confidences.</summary>
    public const string AiClassificationCompleted = nameof(AiClassificationCompleted);
    /// <summary>The LLM could not classify; the rules' type was kept and the document goes to review.</summary>
    public const string AiClassificationFailed = nameof(AiClassificationFailed);
    public const string ReviewEscalated = nameof(ReviewEscalated);
    public const string Approved = nameof(Approved);
    public const string Rejected = nameof(Rejected);
    public const string Returned = nameof(Returned);
    public const string DocumentViewed = nameof(DocumentViewed);
    public const string DocumentContentViewed = nameof(DocumentContentViewed);
    public const string ExtractionViewed = nameof(ExtractionViewed);
    public const string HistoryViewed = nameof(HistoryViewed);
    public const string ReviewWorkspaceOpened = nameof(ReviewWorkspaceOpened);
    public const string DocumentDownloaded = nameof(DocumentDownloaded);
    public const string ExportGenerated = nameof(ExportGenerated);
    public const string ExportQueued = nameof(ExportQueued);
    public const string ExportStarted = nameof(ExportStarted);
    public const string ExportSucceeded = nameof(ExportSucceeded);
    public const string ExportFailed = nameof(ExportFailed);
    public const string ExportMarkedPermanentFailure = nameof(ExportMarkedPermanentFailure);
    public const string ExportManualRetryRequested = nameof(ExportManualRetryRequested);
    public const string ExportManualRetryStarted = nameof(ExportManualRetryStarted);

    /// <summary>Metadata keys used by failure events.</summary>
    public static class ErrorMetadata
    {
        public const string ErrorCode = "errorCode";
        public const string ErrorSource = "errorSource";
        public const string Message = "message";
        public const string StackTraceId = "stackTraceId";
    }

    public readonly record struct Definition(string Label, string Category, string Key);

    /// <summary>Raw action -> (label, category, canonical key). The key de-duplicates aliases and cross-store duplicates.</summary>
    public static readonly IReadOnlyDictionary<string, Definition> Catalogue = new Dictionary<string, Definition>(StringComparer.Ordinal)
    {
        [DocumentRegistered] = new("Document Registered", HistoryCategories.System, DocumentRegistered),
        [DocumentUploaded] = new("Document Uploaded", HistoryCategories.System, DocumentUploaded),
        [ProcessingQueued] = new("Processing Queued", HistoryCategories.System, ProcessingQueued),
        [ProcessingStarted] = new("Processing Started", HistoryCategories.System, ProcessingStarted),
        [ProcessingCompleted] = new("Processing Completed", HistoryCategories.System, ProcessingCompleted),
        [ProcessingFailed] = new("Processing Failed", HistoryCategories.Error, ProcessingFailed),
        [OcrStarted] = new("OCR Started", HistoryCategories.System, OcrStarted),
        [OcrRequested] = new("OCR Started", HistoryCategories.System, OcrStarted),
        [OcrCompleted] = new("OCR Completed", HistoryCategories.System, OcrCompleted),
        [OcrFailed] = new("OCR Failed", HistoryCategories.Error, OcrFailed),
        [OcrNotNeeded] = new("OCR Not Needed", HistoryCategories.System, OcrNotNeeded),
        [ClassificationStarted] = new("Classification Started", HistoryCategories.System, ClassificationStarted),
        [ClassificationCompleted] = new("Document Classified", HistoryCategories.Workflow, ClassificationCompleted),
        [SchemaAssigned] = new("Schema Assigned", HistoryCategories.Workflow, SchemaAssigned),
        [DocumentStatusChanged] = new("Document Status Changed", HistoryCategories.Workflow, DocumentStatusChanged),
        [DocumentArchived] = new("Document Archived", HistoryCategories.Workflow, DocumentArchived),
        [ClassificationFailed] = new("Classification Failed", HistoryCategories.Error, ClassificationFailed),
        [ClassificationOverridden] = new("Classification Overridden", HistoryCategories.UserAction, ClassificationOverridden),
        [ExtractionStarted] = new("Extraction Started", HistoryCategories.System, ExtractionStarted),
        [ExtractionCompleted] = new("Extraction Completed", HistoryCategories.System, ExtractionCompleted),
        [ExtractionFailed] = new("Extraction Failed", HistoryCategories.Error, ExtractionFailed),
        [ExtractionFallbackUsed] = new("Extraction Fallback Used", HistoryCategories.Error, ExtractionFallbackUsed),
        [ExtractionEmpty] = new("Extraction Empty", HistoryCategories.Error, ExtractionEmpty),
        [ValidationFailed] = new("Validation Failed", HistoryCategories.Error, ValidationFailed),
        [WorkflowFailed] = new("Workflow Failed", HistoryCategories.Error, WorkflowFailed),
        [ReviewFailed] = new("Review Failed", HistoryCategories.Error, ReviewFailed),
        [ReviewRequired] = new("Review Required", HistoryCategories.Workflow, ReviewRequired),
        [AutoApproved] = new("Auto Approved", HistoryCategories.Workflow, AutoApproved),
        [ReviewCreated] = new("Review Created", HistoryCategories.Review, ReviewCreated),
        [ReviewAssigned] = new("Review Assigned", HistoryCategories.Review, ReviewAssigned),
        [ReviewReassigned] = new("Review Reassigned", HistoryCategories.Review, ReviewReassigned),
        [ReviewStarted] = new("Review Started", HistoryCategories.Review, ReviewStarted),
        [DocumentReviewOpened] = new("Review Started", HistoryCategories.Review, ReviewStarted),
        [ReviewLocked] = new("Review Locked", HistoryCategories.Review, ReviewLocked),
        [ReviewUnlocked] = new("Review Released", HistoryCategories.Review, ReviewUnlocked),
        [ReviewReleased] = new("Review Released", HistoryCategories.Review, ReviewUnlocked),
        [ReviewDraftSaved] = new("Review Draft Saved", HistoryCategories.Review, ReviewDraftSaved),
        [ReviewFieldsUpdated] = new("Review Fields Updated", HistoryCategories.Review, FieldModified),
        [FieldModified] = new("Field Modified", HistoryCategories.Review, FieldModified),
        [FieldValidated] = new("Field Validated", HistoryCategories.Review, FieldValidated),
        [FieldCorrected] = new("Field Corrected", HistoryCategories.Review, FieldCorrected),
        [ReviewCompleted] = new("Review Completed", HistoryCategories.Review, ReviewCompleted),
        [ReviewApproved] = new("Approved", HistoryCategories.Review, ReviewApproved),
        [ReviewRejected] = new("Rejected", HistoryCategories.Review, ReviewRejected),
        [ReviewSuperseded] = new("Review Replaced (Schema Changed)", HistoryCategories.Review, ReviewSuperseded),
        [ReprocessRequested] = new("Reprocessing Requested", HistoryCategories.Workflow, ReprocessRequested),
        [SchemaRematched] = new("Matched to Updated Schema", HistoryCategories.Workflow, SchemaRematched),
        [SchemaPicked] = new("Schema Picked", HistoryCategories.Workflow, SchemaPicked),
        [SavedExtractionReused] = new("Classified Again (Saved Extraction)", HistoryCategories.Workflow, SavedExtractionReused),
        [AiExtractionCompleted] = new("AI Extraction Completed", HistoryCategories.System, AiExtractionCompleted),
        [AiExtractionFailed] = new("AI Unavailable, Rules Result Used", HistoryCategories.Error, AiExtractionFailed),
        [AiClassificationCompleted] = new("AI Classification Completed", HistoryCategories.System, AiClassificationCompleted),
        [AiClassificationFailed] = new("AI Classification Unavailable, Rules Type Used", HistoryCategories.Error, AiClassificationFailed),
        [ReviewEscalated] = new("Review Escalated", HistoryCategories.Review, ReviewEscalated),
        [Approved] = new("Approved", HistoryCategories.Review, ReviewApproved),
        [Rejected] = new("Rejected", HistoryCategories.Review, ReviewRejected),
        [Returned] = new("Returned", HistoryCategories.Review, Returned),
        [DocumentViewed] = new("Document Viewed", HistoryCategories.UserAction, DocumentViewed),
        [DocumentContentViewed] = new("Document Viewed", HistoryCategories.UserAction, DocumentViewed),
        [ExtractionViewed] = new("Extraction Viewed", HistoryCategories.UserAction, ExtractionViewed),
        [HistoryViewed] = new("History Viewed", HistoryCategories.UserAction, HistoryViewed),
        [ReviewWorkspaceOpened] = new("Review Workspace Opened", HistoryCategories.UserAction, ReviewWorkspaceOpened),
        [DocumentDownloaded] = new("Document Downloaded", HistoryCategories.UserAction, DocumentDownloaded),
        [ExportGenerated] = new("Export Generated", HistoryCategories.UserAction, ExportGenerated),
        [ExportQueued] = new("Export Queued", HistoryCategories.Workflow, ExportQueued),
        [ExportStarted] = new("Export Started", HistoryCategories.Workflow, ExportStarted),
        [ExportSucceeded] = new("Export Succeeded", HistoryCategories.Workflow, ExportSucceeded),
        [ExportFailed] = new("Export Failed", HistoryCategories.Error, ExportFailed),
        [ExportMarkedPermanentFailure] = new("Export Marked Permanent Failure", HistoryCategories.Error, ExportMarkedPermanentFailure),
        [ExportManualRetryRequested] = new("Export Manual Retry Requested", HistoryCategories.UserAction, ExportManualRetryRequested),
        [ExportManualRetryStarted] = new("Export Manual Retry Started", HistoryCategories.Workflow, ExportManualRetryStarted)
    };
}
