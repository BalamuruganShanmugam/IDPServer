# WP-007 Processing Status

## 1. Purpose

Define the canonical processing status contract for the client status module.

## 2. Dependencies

Requires the shared lifecycle model from:

- [Foundation Architecture](../architecture/foundation-architecture.md)
- [Document Lifecycle Model v1.0](../architecture/document-lifecycle-model.md)

## 3. Status Response DTO

```json
{
  "documentId": "95dbc32b-a9b9-4454-85af-2c45e6a1f1d5",
  "documentName": "InsuranceClaim_sample.pdf",
  "documentType": "InsuranceClaim",
  "documentStatus": "Processing",
  "currentStage": "Registered",
  "progress": 5,
  "confidence": 0,
  "startTime": "2026-10-15T10:00:00Z",
  "lastUpdated": "2026-10-15T10:01:00Z",
  "durationLabel": "10s",
  "messages": []
}
```

## 4. Lifecycle State Model

### 4.1 DocumentStatus

- Uploaded
- Processing
- ReviewRequired
- Completed
- Failed

### 4.2 CurrentStage

- Registered
- Queued
- OCRProcessing
- OCRCompleted
- ClassificationProcessing
- ClassificationCompleted
- ExtractionProcessing
- ExtractionCompleted
- ValidationRequired
- Approved
- Completed
- Failed

## 5. Progress Mapping

- Registered = 5%
- Queued = 10%
- OCRProcessing = 25%
- OCRCompleted = 35%
- ClassificationProcessing = 50%
- ClassificationCompleted = 60%
- ExtractionProcessing = 75%
- ExtractionCompleted = 85%
- ValidationRequired = 90%
- Approved = 95%
- Completed = 100%

## 6. State Transitions

Expected progression:

Registered → Queued → OCRProcessing → OCRCompleted → ClassificationProcessing → ClassificationCompleted → ExtractionProcessing → ExtractionCompleted → ValidationRequired → Approved → Completed

ReviewRequired may branch from validation or confidence failure points.

## 7. Contract Rules

- return the status DTO directly, without an extra wrapper
- keep the contract strict for schema validation
- do not reuse upload DTOs for status responses
- repository and status must expose the same lifecycle vocabulary

## 8. Acceptance Criteria

- status endpoint returns the canonical `DocumentStatusDto`
- schema validation can pass without weakening the contract
- progress is derived from the stage model
- client status polling can rely on stable field names
