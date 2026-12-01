# WP-009 Extraction Viewer Prompt

Use this prompt to implement WP-009 as a production-ready enterprise module.

## Objective

Implement the Extraction Viewer module for the Bold IDP platform.

The module must display extracted document fields, extraction confidence, extraction metadata, lifecycle information, and prepare the foundation for Review & Validation (WP-010).

Workflow:

Upload → Repository → Status → Classification → Extraction Viewer (WP-009) → Review & Validation (WP-010) → Completed

## Mandatory First Step

Before implementation:

- update all specification documents
- do not begin implementation until specifications are updated
## Specification Updates

Update:
Include:

- Business Requirements
- User Stories
- API Contracts
- Client Contracts
- Navigation Design
- Security Model
- Validation Rules
- Audit Requirements
- Acceptance Criteria

## Architecture Updates

- docs/architecture/extraction-field-contracts.md
- docs/architecture/extraction-review-flow.md
- docs/architecture/field-confidence-strategy.md

Shared client models are optional and may be added by a frontend workspace if needed.

## Server Implementation

### Mandatory Server Extraction Engine

Primary Extraction Engine:

- Syncfusion Smart Data Extraction

Fallback:

- Configurable OCR/Text Extraction Provider

Raw PDF parsing responses are not acceptable for the WP-009 API contract.

### Extraction Engine Requirements

- Use Syncfusion Smart Data Extraction services as the primary extraction engine.
- Extraction results exposed through GET /api/v1/documents/{documentId}/extraction must originate from the Syncfusion extraction pipeline and not from raw PDF text parsing.
- The implementation must not expose raw PDF binary content, PDF stream fragments, internal PDF objects, or compressed PDF metadata.
- Invalid extraction examples such as x^XM... are not acceptable.
- Valid extraction examples must return business-friendly field names and values.

### Business Field Requirement

The extraction engine must return business-friendly structured fields.

Examples:

- Invoice:
	- Invoice Number
	- Invoice Date
	- Vendor Name
	- Total Amount
	- Tax Amount
- Insurance Claim:
	- Claim Number
	- Policy Number
	- Claim Date
	- Customer Name
	- Claim Amount
- Purchase Order:
	- PO Number
	- Supplier
	- Order Date
	- Total

### Confidence Requirement

Each extracted field must include:

- Confidence
- Source
- PageNumber

Example:

{
	"fieldName": "Claim Number",
	"fieldValue": "CLM-10001",
	"confidence": 98.2,
	"pageNumber": 1,
	"source": "SyncfusionSmartExtraction"
}

### Endpoint

GET /api/v1/documents/{documentId}/extraction

### Response Contract

Return a flat DocumentExtractionDto with:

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

Each field must include:

- FieldName
- FieldValue
- Confidence
- PageNumber
- Source
- ValidationStatus
- BoundingBoxReference
- Metadata

### Audit Requirements

Every extraction request must record:

- DocumentId
- UserId
- Timestamp
- CorrelationId

### Extraction Verification Gate

Before WP-009 can be marked complete, verify:

- InsuranceClaim.pdf uploads successfully
- Claim Number is extracted
- Policy Number is extracted
- Customer Name is extracted
- business fields are returned
- confidence scores are returned
- no binary PDF data is returned
- no corrupted text is returned
- extraction source is Syncfusion Smart Data Extraction

## Client Implementation

Route:

- /documents/{documentId}/extraction

Navigation:

- Repository → Status → Classification → Extraction
- pass documentId dynamically
- do not hardcode identifiers

Page sections:

1. Document Summary
2. Extraction Metrics
3. Extracted Fields Grid
4. Field Details Panel
5. Confidence Visualization

Use Syncfusion EJ2 Grid, ProgressBar, Badge, and Card.

State management:

- React Query
- central API client
- typed DTO mapping
- no local mock data

Shared client models are optional and may be added by a frontend workspace if needed.

## Lifecycle Integration

Display lifecycle data returned by the server:

- DocumentStatus
- CurrentStage
- Progress

Use the canonical lifecycle model:

Processing → ClassificationCompleted → ExtractionCompleted → ReviewRequired → Approved → Completed

## Security Requirements

- display-only access for extraction data
- no field editing in WP-009
- editing begins in WP-010

## Testing Requirements

Backend:

- DTO tests
- service tests
- API integration tests

Frontend:

- component tests
- route tests
- API contract tests

## Acceptance Criteria

- extraction navigation works
- extraction page loads successfully
- extracted fields render
- confidence values render
- lifecycle information is displayed
- filtering and search are supported
- responsive design works
- accessibility passes
- API returns DocumentExtractionDto
- no mock data is used
- audit information is available
- specifications and architecture documents are updated

## Deliverables

- updated specifications
- updated architecture documents
- backend DTOs
- backend API
- frontend models
- extraction viewer UI
- navigation integration
- lifecycle integration
- automated tests
- documentation updates
