# WP-009 Extraction Viewer

## 1. Purpose

Define the enterprise extraction viewer requirements for the Bold IDP platform.

The module must present extracted document fields, confidence information, lifecycle metadata, and audit-ready extraction context before Review & Validation (WP-010).

## 2. Business Requirements

### 2.1 User Story 1

As a business user, I want to view extracted document data so that I can validate information before approval.

### 2.2 User Story 2

As a reviewer, I want to view extraction confidence so that I can identify low-confidence fields.

### 2.3 User Story 3

As an administrator, I want extraction metadata available so that audit and troubleshooting are possible.

## 3. S-001 Verification Gate

The extraction viewer must not assume unverified smart-extraction capabilities.

Before any highlight-rich review experience is implemented, the platform must rely on the verified S-001 documentation set:

- [Smart Extraction Integration](../architecture/smart-extraction-integration.md)
- [Extraction Engine Capability Assessment](../architecture/extraction-engine-capability-assessment.md)
- [Extraction Response Contract](../architecture/extraction-response-contract.md)
- [Extraction Confidence Model](../architecture/extraction-confidence-model.md)

## 4. Dependencies

Requires:

- [Foundation Architecture](../architecture/foundation-architecture.md)
- [Document Lifecycle Model v1.0](../architecture/document-lifecycle-model.md)
- [WP-007 Processing Status](WP-007-processing-status.md)
- [WP-008 Classification Viewer](WP-008-classification-viewer.md)
- [WP-010 Review & Validation](WP-010-review-validation.md)

## 5. Lifecycle Inputs

The extraction page must consume the canonical lifecycle fields returned by the server:

- DocumentStatus
- CurrentStage
- Progress
- DocumentId
- DocumentName
- DocumentType

Relevant stages include:

- ExtractionProcessing
- ExtractionCompleted
- ValidationRequired
- Approved

The extraction viewer must not introduce a new lifecycle vocabulary.

## 6. Navigation Design

The client navigation flow is:

Repository → Status → Classification → Extraction

The documentId must be passed dynamically through every route segment and query interaction.

Hardcoded identifiers are not permitted.

Target route:

- /documents/{documentId}/extraction

## 7. API Contract

### 7.1 Endpoint

GET /api/v1/documents/{documentId}/extraction

### 7.2 Response Contract

The extraction endpoint must return a flat, schema-stable DTO.

Required response fields:

- DocumentId
- DocumentName
- DocumentType
- DocumentStatus
- CurrentStage
- Progress
- OverallConfidence
- ExtractedAt
- ExtractionEngine
- ExtractionVersion
- TotalFields
- HighConfidenceFields
- MediumConfidenceFields
- LowConfidenceFields
- Fields

### 7.3 Field Contract

Each extracted field must support:

- FieldName
- FieldValue
- Confidence
- PageNumber
- Source
- ValidationStatus
- BoundingBoxReference
- Metadata

## 8. Client Contract

Shared client models must be declared as typed DTOs and used through a central API client.

Required shared client models:

- DocumentExtractionDto
- ExtractedFieldDto

Client behavior requirements:

- use React Query for retrieval and caching
- avoid local mock data
- avoid hardcoded responses
- support loading, empty, timeout, failure, and unauthorized states

## 9. Page Structure

### 9.1 Document Summary

Display:

- Document Name
- Document Type
- Document Status
- Current Stage
- Progress
- Overall Confidence
- Extraction Timestamp

### 9.2 Extraction Metrics

Display:

- Total Fields
- High Confidence Fields
- Medium Confidence Fields
- Low Confidence Fields

Confidence categories:

- High: 90% and above
- Medium: 75% to 89%
- Low: below 75%

### 9.3 Extracted Fields Grid

Use Syncfusion EJ2 Grid.

Columns:

- Field Name
- Field Value
- Confidence
- Page Number
- Source
- Validation Status

Grid capabilities:

- sorting
- filtering
- paging
- search
- export readiness

### 9.4 Field Details Panel

Selecting a field must display:

- Field Name
- Field Value
- Confidence
- Source
- Page Number
- Field Metadata

This panel must remain ready for WP-011 review actions.

### 9.5 Confidence Visualization

Use Syncfusion:

- ProgressBar
- Badge
- Card

Color rules:

- Green: confidence 90 and above
- Orange: confidence 75 to 89
- Red: confidence below 75

## 10. Security Model

The extraction viewer is display-only.

Requirements:

- no field editing in WP-009
- no inline data mutation on the client
- unauthorized requests must be rejected by the API layer
- future edit actions belong to WP-010

## 11. Validation Rules

- documentId is required
- response shape must remain flat and predictable
- confidence values must remain numeric and bounded to 0-100
- empty extraction results must render an explicit empty state
- low-confidence fields must be visually distinguishable

## 12. Audit Requirements

Every extraction request must record:

- DocumentId
- UserId
- Timestamp
- CorrelationId

The audit trail must support future compliance requirements and traceability across the workflow.

## 13. Acceptance Criteria

- Repository navigation works to the extraction viewer
- Status navigation works to the extraction viewer
- the extraction page loads successfully
- extracted fields render from the API
- confidence values render from the API
- lifecycle information is displayed from the server contract
- filtering and search are supported in the grid
- the view is responsive on desktop, tablet, and mobile
- accessibility requirements are satisfied
- the API returns DocumentExtractionDto
- no mock data is used in the implementation
- audit information is captured for extraction access
- specifications and architecture documents are updated

## 14. Verification Notes

Current verified findings:

- Syncfusion Smart Data Extraction packages are present in the infrastructure project.
- The extraction provider uses a reflection-based adapter with OCR fallback.
- Confidence and source/page metadata are surfaced by the current API contract.
- Bounding-box geometry has not yet been verified as native SDK output.

## 15. Extraction Persistence Architecture

Extraction data must be stored as the authoritative source of truth before it is consumed by the viewer.

### 15.1 Storage Design

- Persist a complete extraction session per document.
- Persist extracted business fields as independent field records.
- Persist field metadata exactly as returned by the extraction engine.

### 15.2 Data Ownership

- The extraction store owns persisted extraction sessions.
- The document repository may hold denormalized extraction snapshots for compatibility.
- The extraction viewer must read persisted extraction data.

### 15.3 Extraction Lifecycle

- Upload
- Classification
- Extraction persistence
- Extraction retrieval
- Review consumption

## 16. Extraction Storage Strategy

### 16.1 Extraction Session Storage

- Persist one extraction session per extraction pass.
- Store document id, document type, engine name, engine version, overall confidence, and extraction timestamp.

### 16.2 Field Storage

- Store each business field independently.
- Preserve field identity, field value, confidence, page number, source, validation status, and location metadata.

### 16.3 Metadata Storage

- Store raw native metadata payloads without transformation.
- Do not normalize or recompute bounding data.

### 16.4 Confidence Storage

- Persist field confidence as authoritative data.
- Persist document confidence as authoritative data.
- Do not recalculate confidence in the viewer.

### 16.5 Confidence Persistence Strategy

- Field confidence is stored on the field row.
- Document confidence is stored on the extraction session.
- Confidence source must be preserved when available.

## 17. Location Metadata Persistence

### 17.1 Bounding Boxes

- Preserve native bounding boxes exactly as returned.

### 17.2 Coordinates

- Store native coordinate payloads without conversion.

### 17.3 Regions

- Persist region metadata only if it exists in the source payload.

### 17.4 Polygons

- Persist polygon metadata exactly as returned.

### 17.5 OCR Metadata

- Preserve OCR positional metadata when provided.

## 18. Review Workspace Dependencies

### 18.1 WP-010 Dependencies

- Uses persisted extraction data.
- Uses persisted confidence and location metadata.
- Uses persisted validation status.

### 18.2 WP-011 Dependencies

- Uses persisted extraction data for document viewing.
- Uses highlight metadata for navigation and review.

## 19. Audit Requirements

### 19.1 Audit Events

- ExtractionPersisted
- ExtractionViewed
- FieldViewed
- MetadataViewed

### 19.2 Correlation IDs

- Persist correlation identifiers with extraction events.
- Preserve tenant context and user context.

### 19.3 Review Audit Requirements

- Record who viewed extraction data.
- Record when extraction data was persisted.
- Record which extraction session was consumed by review workflows.

