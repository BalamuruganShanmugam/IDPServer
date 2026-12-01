# WP-011 Document Viewer

## 1. Purpose

Define the enterprise document viewer requirements for the Bold IDP platform.

The viewer must load the original uploaded document from durable storage, expose secure viewer metadata, support inline PDF viewing and download, and reuse the canonical lifecycle model without introducing a separate viewer state system.

## 2. Business Requirements

### 2.1 User Story 1

As a reviewer, I want to open a stored PDF so that I can inspect the original document while validating extracted fields.

### 2.2 User Story 2

As a business user, I want viewer metadata and lifecycle details so that I can understand the document state before taking action.

### 2.3 User Story 3

As an auditor, I want document access to be logged so that open, view, and download activity is traceable.

### 2.4 User Story 4

As a reviewer, I want extracted fields highlighted so that I can move between the viewer and workflow decisions efficiently.

## 3. Dependencies

Requires:

- [Foundation Architecture](../architecture/foundation-architecture.md)
- [Document Lifecycle Model v1.0](../architecture/document-lifecycle-model.md)
- [Document Storage Architecture](../architecture/document-storage-model.md)
- [Document Content Service](../architecture/document-content-service.md)
- [Viewer Content Delivery](../architecture/viewer-content-delivery.md)
- [File Retention Strategy](../architecture/file-retention-strategy.md)
- [WP-005 Document Upload](WP-005-document-upload.md)
- [WP-006 Enterprise Work Inbox Redesign](WP-006-document-repository.md)
- [WP-007 Processing Status](WP-007-processing-status.md)
- [WP-008 Classification Viewer](WP-008-classification-viewer.md)
- [WP-009 Extraction Viewer](WP-009-extraction-viewer.md)
- [WP-010 Review & Validation](WP-010-review-validation.md)

## 4. Lifecycle Inputs

The viewer must consume the canonical lifecycle fields returned by the server:

- DocumentId
- DocumentName
- DocumentType
- DocumentStatus
- CurrentStage
- Progress

Relevant stages include:

- OCRCompleted
- ClassificationCompleted
- ExtractionCompleted
- ValidationRequired
- InReview
- Approved
- Completed

The viewer must not introduce a new lifecycle vocabulary.

## 5. Content Delivery Model

The viewer must use the same durable uploaded file for both extraction and rendering.

Required endpoints:

- GET /api/v1/documents/{documentId}/content
- GET /api/v1/documents/{documentId}/file

The content endpoint returns viewer content information, including the resolved file URL.

The file endpoint streams the original PDF and supports inline viewing, download, and range-enabled access for large files.

## 6. Response Contract

The workspace contract must be flat and predictable at the boundary while still allowing nested metadata and highlight collections.

Required viewer metadata fields:

- DocumentId
- TenantId
- DocumentName
- DocumentType
- DocumentStatus
- CurrentStage
- Progress
- ContentType
- ContentLength
- CanDownload
- ViewerUrl
- DownloadUrl

Required viewer content info fields:

- DocumentId
- DocumentName
- ContentType
- ViewerUrl
- DocumentAvailable
- CanDownload

Required workspace fields:

- Metadata
- Highlights
- Summary
- AvailableActions

Required review workspace viewer fields:

- DocumentAvailable
- ViewerUrl
- CanDownload

## 7. Highlighting Model

The viewer must expose highlight metadata derived from extracted fields.

Required highlight properties:

- FieldName
- FieldValue
- PageNumber
- Confidence
- HighlightClass
- BoundingBoxReference
- Source

Highlight classes:

- HighConfidence
- MediumConfidence
- LowConfidence

## 8. Security Model

The viewer is authenticated and tenant-aware.

Requirements:

- requests must be rejected when the document is not accessible to the current tenant
- viewer actions must respect authenticated user context
- download access must be explicitly authorized
- content access must not bypass the API layer
- file streaming must be denied when ownership or tenant checks fail
- audit logging must include actor and correlation context

## 9. Audit Requirements

Every document viewer interaction must record:

- DocumentId
- UserId
- Action
- Timestamp
- CorrelationId

Required actions:

- DocumentViewed
- DocumentDownloaded
- DocumentMetadataViewed
- DocumentContentViewed
- DocumentWorkspaceOpened

## 10. Validation Rules

- documentId is required
- tenant identity must be validated against the document
- file content must be available from durable storage or persisted document bytes
- viewer metadata must be returned even when the document is not downloaded
- content info must return a viewer URL even when the content is unavailable
- highlight collections must be empty rather than null when no extraction data exists

## 11. Acceptance Criteria

- content can be retrieved for an authorized document
- metadata can be retrieved for an authorized document
- workspace summary can be retrieved for an authorized document
- lifecycle fields are returned from the shared server contract
- extracted fields are represented as highlights
- authorized users can open the original PDF from storage
- unauthorized or cross-tenant access is rejected
- view and download activity is audited
- specifications and architecture documents are updated
