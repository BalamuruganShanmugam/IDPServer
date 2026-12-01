# WP-005 Document Upload

## 1. Purpose

Define the enterprise document upload workflow for the Bold IDP platform.

The upload pipeline must permanently store the original file, register the document record, make the same source document available for extraction and review, and preserve the upload for future audit and viewer operations.

## 2. Dependencies

Requires:

- [Foundation Architecture](../architecture/foundation-architecture.md)
- [Document Lifecycle Model v1.0](../architecture/document-lifecycle-model.md)
- [Document Storage Architecture](../architecture/document-storage-model.md)
- [Document Content Service](../architecture/document-content-service.md)
- [File Retention Strategy](../architecture/file-retention-strategy.md)
- [Viewer Content Delivery](../architecture/viewer-content-delivery.md)

Also aligned with:

- [WP-007 Processing Status](WP-007-processing-status.md)
- [WP-009 Extraction Viewer](WP-009-extraction-viewer.md)
- [WP-010 Review & Validation](WP-010-review-validation.md)
- [WP-011 Document Viewer](WP-011-document-viewer.md)

## 3. Upload Workflow

Required flow:

Upload → Persist File → Create Document Record → Store Path → Extract Data → Persist Extraction → Return Response

The saved file path becomes the source of truth for downstream viewer and audit operations.

## 4. Storage Requirements

Uploaded files must be saved locally and not depend on temporary upload buffers.

Required metadata:

- StoragePath
- ContentType
- FileSize
- FileHash
- UploadedAt

Recommended path structure:

storage/documents/YYYY/MM/documentId.pdf

The storage strategy must preserve the original document so it can be opened later by the review workspace and the PDF viewer.

## 5. Business Requirements

### 5.1 User Story 1

As a user, I want uploaded files to be stored permanently so that they can be processed later.

### 5.2 User Story 2

As a reviewer, I want the original file to remain available so that the review workspace can load the PDF.

### 5.3 User Story 3

As an auditor, I want upload events to be traceable so that document availability can be proven later.

## 6. Validation Rules

- a file is required for upload
- the upload must capture the original content type
- the upload must capture the file size and hash
- the storage path must be persisted with the document
- extraction must still run from the uploaded document
- the stored file must be available to the viewer after upload

## 7. API Expectations

The upload endpoint must return the document identifier and lifecycle state after the file is saved and extraction begins.

The upload flow must not break:

- smart extraction verification
- extraction persistence
- review workspace loading
- repository navigation

## 8. Acceptance Criteria

- uploaded file is saved locally
- storage path is persisted
- document record references the stored file
- extraction continues from the same uploaded document
- review workspace can load the original file
- PDF viewer can load the original file
- upload workflow remains auditable
- specifications and architecture documents are updated
