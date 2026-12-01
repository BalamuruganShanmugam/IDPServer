# Bold IDP Server POC Scope

## 1. In Scope

- GET /api/v1/documents
- POST /api/v1/documents/upload
- GET /api/v1/documents/{id}/status
- GET /api/v1/documents/{id}/ocr
- GET /api/v1/documents/{id}/extraction
- GET /api/v1/dashboard

## 2. POC Behavior

### Upload

- accept PDF input
- validate size
- validate type
- create a document id
- persist the document in an in-memory repository for the POC
- return upload result with ingestion state only
- expose document status, current stage, and progress on the upload response

### Documents List

- return deterministic document summaries for seeded and uploaded documents
- support client dashboards and landing views

### Status

- support the canonical lifecycle states DocumentStatus and CurrentStage
- CurrentStage should support Registered, Queued, OCRProcessing, OCRCompleted, ClassificationProcessing, ClassificationCompleted, ExtractionProcessing, ExtractionCompleted, ValidationRequired, Approved, Completed, and Failed
- return document status, current stage, progress, confidence, and lifecycle timestamps for a document

### OCR

- return a deterministic mock OCR payload
- include provider, confidence, OCR text, and processed timestamp

### Extraction

- return a deterministic mock extraction payload
- include normalized extracted fields, provider, raw payload metadata, and processed timestamp

### Dashboard

- return mock counts and recent document summaries

## 3. Out of Scope

- persistence
- authentication implementation beyond agreed baseline
- real OCR providers
- real extraction models
- queue infrastructure
- analytics persistence
