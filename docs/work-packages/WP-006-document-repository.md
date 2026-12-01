# WP-006 Enterprise Work Inbox Redesign

## 1. Purpose

Transform the document repository into the enterprise Document Work Inbox and make it the primary entry point into the IDP Review Workspace.

## 2. Dependencies

Requires the shared lifecycle model from:

- [Foundation Architecture](../architecture/foundation-architecture.md)
- [Document Lifecycle Model v1.0](../architecture/document-lifecycle-model.md)

Also aligned with:

- [Document Work Inbox Architecture](../architecture/document-work-inbox.md)
- [Repository Status Mapping](../architecture/repository-status-mapping.md)
- [Review Workspace Integration](../architecture/review-workspace-integration.md)
- [Document Assignment Model](../architecture/document-assignment-model.md)
- [WP-007 Processing Status](WP-007-processing-status.md)
- [WP-008 Classification Viewer](WP-008-classification-viewer.md)
- [WP-009 Extraction Viewer](WP-009-extraction-viewer.md)
- [WP-010 Review & Validation](WP-010-review-validation.md)
- [WP-011 Document Viewer](WP-011-document-viewer.md)

## 3. Repository Contract

The repository API must remain on GET /api/v1/documents and return inbox-ready items rather than raw technical processing rows.

Canonical item shape:

```json
{
  "documentId": "95dbc32b-a9b9-4454-85af-2c45e6a1f1d5",
  "documentName": "InsuranceClaim_sample.pdf",
  "documentType": "InsuranceClaim",
  "schema": "InsuranceClaimSchema",
  "businessStatus": "Processing",
  "confidence": 98.5,
  "source": "Upload",
  "assignedTo": "Jane Reviewer",
  "receivedAt": "2026-10-15T10:00:00Z",
  "priority": "High",
  "requiresReview": false,
  "extractionEngine": "Syncfusion Smart Data Extraction",
  "extractionVersion": "34.1.33",
  "extractedAt": "2026-10-15T10:02:00Z",
  "createdAt": "2026-10-15T10:00:00Z",
  "createdBy": "John"
}
```

The repository must not expose technical stage names as the primary business-facing state.

## 4. Repository Grid Fields

The repository grid should show:

- Document Name
- Document Type
- Schema
- Business Status
- Confidence
- Source
- Assigned To
- Received At
- Priority
- Requires Review
- Extraction Engine
- Extraction Version
- Extracted At

## 5. Lifecycle Requirements

- repository and status modules must share the same lifecycle model
- repository rows must not invent local status values
- progress must be derived from the shared stage mapping
- upload state should appear immediately after document creation
- business status must be derived from the current stage through the shared mapping document
- assignment and source metadata must be preserved from registration through review

## 6. Expected Upload State

Immediately after upload:

- DocumentStatus = Processing
- CurrentStage = Registered
- Progress = 5
- BusinessStatus = Processing
- RequiresReview = false

## 7. Repository and Workspace Entry Points

The work inbox is the primary entry point into the review workspace.

Supported navigation targets:

- repository list
- processing status
- classification viewer
- extraction viewer
- review workspace
- document viewer

## 8. Acceptance Criteria

- repository API returns the inbox contract without breaking existing routes
- repository grid can render business status, assignment, and source data
- repository data remains synchronized with the processing status API
- document identifiers remain unchanged
- smart extraction verification metadata is available for review routing
