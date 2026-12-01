# WP-010 Review Validation

## 1. Purpose

Define the review validation workflow that ensures a document can be opened in the review workspace with a reliable content source, accurate extraction state, and safe fallback behavior when data is incomplete.

## 2. Scope

This work package covers:

- review workspace access for uploaded documents
- validation of repository, extraction, and storage state before loading the workspace
- loading the original stored PDF for preview and PDF viewing
- handling documents that have extraction data but do not yet have a classification result
- surfacing clear document availability status in the workspace
- supporting content-backed review even when classification is still pending

Out of scope:

- OCR engine implementation
- classification algorithm design
- user interface styling beyond required state indicators
- retention policy automation

## 3. Current Behavior

The review workspace is opened from the repository and document list views. A document may have one or more of the following states:

- uploaded and stored
- extracted
- classified
- assigned for review
- completed

The workspace must remain accessible when the document has a valid stored file and extraction context, even if classification is not yet available. Previously, the workspace could fail with a conflict response when classification data was missing. That behavior is no longer acceptable for documents that are otherwise available for review.

## 4. Validation Rules

Before opening the review workspace, the server must confirm:

1. The document exists.
2. The document belongs to the current tenant.
3. The document has a valid stored file reference or accessible content source.
4. The file can be streamed for preview and PDF viewing.
5. The extraction context is available or can be represented as pending.
6. The document is not in a terminal error state that prevents review.

A missing classification result must not block workspace loading by itself.

## 5. Storage-Aware Review Loading

The review workspace is now file-backed rather than mock-backed. The server resolves the document content through the storage service and exposes the file stream separately from metadata.

Recommended loading sequence:

1. Load workspace metadata.
2. Resolve the content information response.
3. Confirm the file is available for streaming.
4. Open the PDF preview from the stored file endpoint.
5. Display extraction and review state alongside the document.

If the file is unavailable, the workspace should still return a valid response with an explicit unavailable state rather than failing with a conflict.

## 6. API Expectations

The review workflow relies on these server capabilities:

- a workspace query that returns document, extraction, and review metadata
- a content-info response that describes the stored file
- a file streaming endpoint for the original PDF
- validation that permits documents with extraction data but no classification result

The workspace response should provide enough detail for the client to decide whether preview, review, or fallback messaging is appropriate.

## 7. Error Handling

Use explicit status states instead of generic conflicts wherever possible.

Examples:

- document not found
- unauthorized tenant access
- content unavailable
- file storage missing
- extraction pending
- review data incomplete

A `409 Conflict` should be reserved for true state conflicts, not for documents that are simply awaiting classification.

## 8. Acceptance Criteria

- A repository document can open in the review workspace when a stored file exists.
- A document with extraction data but no classification result does not fail workspace loading.
- The workspace can load preview content from the stored PDF.
- The server returns a clear unavailable state when the file is missing.
- Review validation remains consistent with repository, extraction, and storage state.
- Regression coverage confirms the repository click path succeeds for valid uploaded documents.

## 9. Traceability

Related architecture and work-package references:

- [WP-005 Document Upload](WP-005-document-upload.md)
- [WP-011 Document Viewer](WP-011-document-viewer.md)
- [Document storage model](../architecture/document-storage-model.md)
- [Viewer content delivery](../architecture/viewer-content-delivery.md)
- [Document content service](../architecture/document-content-service.md)

This work package supports the review flow described in the business and HLR documents and aligns with the storage-backed viewer architecture.
