# Foundation Architecture

## 1. Purpose

Define the shared backend foundation for document repository, processing status, classification, extraction, and review modules.

## 2. Scope

This foundation governs the common document lifecycle model used by all Phase 1 workflow modules.

It is the source of truth for:

- document status semantics
- technical processing stages
- derived progress mapping
- repository and status contract alignment
- lifecycle traceability across work packages

## 3. Core Lifecycle Model

### 3.1 DocumentStatus

Business status values:

- Uploaded
- Processing
- ReviewRequired
- Completed
- Failed

### 3.2 CurrentStage

Workflow stage values:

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

### 3.3 Progress Mapping

Progress is derived from the current workflow stage.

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

## 4. Contract Rules

- repository and status APIs must use the same lifecycle fields
- upload must return ingestion state only
- repository views must expose lifecycle fields for grid rendering
- processing status must return the canonical status DTO directly
- no downstream module should define a second lifecycle vocabulary

## 5. Traceability

This foundation is referenced by:

- [Document Lifecycle Model v1.0](document-lifecycle-model.md)
- [Document Lifecycle Traceability Matrix](traceability-matrix.md)
- [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md)
- [WP-007 Processing Status](../work-packages/WP-007-processing-status.md)
- [WP-008 Classification Viewer](../work-packages/WP-008-classification-viewer.md)
- [WP-009 Extraction Viewer](../work-packages/WP-009-extraction-viewer.md)
- [WP-010 Review & Validation](../work-packages/WP-010-review-validation.md)
- [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md)
