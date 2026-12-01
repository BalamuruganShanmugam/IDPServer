# Review Workspace Integration

## 1. Purpose

Define the server-side integration contract for the unified review workspace.

The review workspace aggregates repository, lifecycle, classification, extraction, review, and viewer data into one response for reviewer efficiency.

## 2. Primary Endpoint

GET /api/v1/documents/{documentId}/review-workspace

## 3. Aggregated Sections

The workspace response must aggregate:

- Document
- Lifecycle
- Classification
- Extraction
- Review
- Viewer

## 4. Extraction Verification

The extraction section must expose smart extraction verification metadata:

- extractionEngine
- extractionVersion
- extractedAt

This metadata is used to confirm Syncfusion Smart Data Extraction execution and to support review routing.

## 5. Review Integration Rules

- the workspace must honor tenant isolation and document access validation
- review workspace access must require the appropriate reviewer or approver role
- workspace opening must be audited
- the workspace must not create a new lifecycle vocabulary
- classification, extraction, and viewer data must be projected from the same document context

## 6. Response Expectations

The response should be stable enough for direct client rendering while remaining composed from canonical domain services.

The workspace should allow the client to:

- inspect the document and lifecycle state
- verify classification and extraction outputs
- see viewer metadata and content access state
- understand whether review is required or complete

## 7. Audit Requirements

Opening the review workspace must record:

- DocumentViewed or ReviewWorkspaceOpened as the primary action
- tenant context
- user context
- correlation identifier

## 8. Traceability

- [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md)
- [WP-010 Review & Validation](../work-packages/WP-010-review-validation.md)
- [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md)
- [Document Work Inbox Architecture](document-work-inbox.md)