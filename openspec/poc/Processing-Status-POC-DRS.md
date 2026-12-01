# Processing Status API POC DRS

## 1. Purpose

Define the POC-level contract for document processing status.

## 2. Status Values

### 2.1 DocumentStatus

- Uploaded
- Processing
- ReviewRequired
- Completed
- Failed

### 2.2 CurrentStage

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

## 3. API

- GET /api/v1/documents/{id}/status

## 4. Response Expectations

The status API must return the canonical lifecycle payload:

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

### 4.1 Progress Mapping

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

### 4.2 Lifecycle Notes

- the business status must remain distinct from the processing stage
- the API must not be wrapped in an extra envelope
- the response must be suitable for strict schema validation on the client
