# Document Lifecycle Model v1.0

## 1. Purpose

Define the single source of truth for document lifecycle semantics across repository, processing status, classification, extraction, and review workflows.

This model separates business status from technical processing stage so future work packages can reuse one vocabulary instead of redefining status behavior in each module.

## 2. Lifecycle States

### 2.1 DocumentStatus

Business-facing states:

- Uploaded
- Processing
- ReviewRequired
- Completed
- Failed

### 2.2 CurrentStage

Technical processing stages:

- Registered
- Queued
- OCRProcessing
- OCRCompleted
- ClassificationProcessing
- ClassificationCompleted
- ExtractionProcessing
- ExtractionCompleted
- ValidationRequired
- InReview
- Rejected
- ReprocessRequired
- Approved
- Completed
- Failed

Viewer flows must reuse these stages when surfacing document context in the document viewer workspace.

## 3. Status Definitions

| DocumentStatus | Meaning |
|---|---|
| Uploaded | The document has been accepted into the repository and is ready for workflow processing. |
| Processing | The document is actively moving through OCR, classification, extraction, or validation. |
| ReviewRequired | Automated processing completed with an exception, low confidence, or validation issue that requires human review. |
| Completed | The document has finished the lifecycle successfully. |
| Failed | The document cannot proceed because of an unrecoverable error. |

## 4. Progress Mapping

Progress is a coarse-grained percentage indicator derived from the current stage.

| CurrentStage | Progress |
|---|---|
| Registered | 5% |
| Queued | 10% |
| OCRProcessing | 25% |
| OCRCompleted | 35% |
| ClassificationProcessing | 50% |
| ClassificationCompleted | 60% |
| ExtractionProcessing | 75% |
| ExtractionCompleted | 85% |
| ValidationRequired | 90% |
| InReview | 90% |
| Rejected | 80% |
| ReprocessRequired | 75% |
| Approved | 95% |
| Completed | 100% |

## 5. API Contracts

### 5.1 Upload API

The upload API represents document ingestion only.

It should return:

- document identifier
- document name
- document status
- current stage
- progress
- upload metadata

Upload should not claim the full processing lifecycle is complete.

### 5.2 Processing Status API

Canonical status payload:

```json
{
  "documentId": "...",
  "documentName": "...",
  "documentStatus": "Processing",
  "currentStage": "Registered",
  "progress": 5,
  "confidence": 0,
  "startTime": "...",
  "lastUpdated": "...",
  "durationLabel": "10s",
  "messages": []
}
```

The status API must remain strict and should not be widened into a generic wrapper shape.

### 5.3 Repository API

Repository list and detail payloads should expose:

- document name
- document type
- document status
- current stage
- progress
- upload date
- created by
- confidence

## 6. State Transitions

The expected lifecycle flow is:

Registered → Queued → OCRProcessing → OCRCompleted → ClassificationProcessing → ClassificationCompleted → ExtractionProcessing → ExtractionCompleted → ValidationRequired → Approved → Completed

ReviewRequired may branch from any stage when human review becomes necessary.

InReview represents an assigned human review in progress.

Rejected and ReprocessRequired represent the rejection and rework path.

Failed may branch from any stage when an unrecoverable error occurs.

## 7. Repository Integration

The repository must store the current lifecycle state alongside document metadata.

Required persisted or projected fields include:

- DocumentId
- OriginalFileName
- DisplayFileName
- DocumentStatus
- CurrentStage
- Progress
- CreatedAt
- CreatedBy
- Confidence

The repository grid should display the current business status and the technical stage separately.

## 8. Classification Integration

Classification services should update the current stage while preserving the business status semantics.

Recommended behavior:

- CurrentStage = ClassificationProcessing while classification is active
- CurrentStage = ClassificationCompleted when classification has finished successfully
- CurrentStage = ValidationRequired when low confidence or an exception requires review
- DocumentStatus = Processing while the workflow is active
- DocumentStatus = ReviewRequired when human intervention is needed

## 9. Extraction Integration

Extraction services should update stage and progress without redefining the business lifecycle.

Recommended behavior:

- CurrentStage = ExtractionProcessing while extraction is active
- CurrentStage = ExtractionCompleted when extraction has finished successfully
- CurrentStage = ValidationRequired when post-extraction validation is required
- DocumentStatus = Processing until the workflow reaches review or completion

## 10. Review Integration

Review workflows should transition documents from extraction or validation outcomes into completion or rework states.

Recommended transitions:

- ExtractionCompleted milestone → ReviewRequired
- ReviewRequired → Completed
- ReviewRequired → Failed when review cannot recover the document

## 11. Traceability

This lifecycle model is referenced by:

- [Traceability Matrix](traceability-matrix.md)
- [Server Solution Architecture](../../openspec/architecture/Server-Solution-Architecture.md)
- [Processing Status API POC DRS](../../openspec/poc/Processing-Status-POC-DRS.md)
- [Phase 1 Core IDP Harness](../harness/Phase-1-Core-IDP-Harness.md)
- [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md)
- [WP-010 Review & Validation](../work-packages/WP-010-review-validation.md)
