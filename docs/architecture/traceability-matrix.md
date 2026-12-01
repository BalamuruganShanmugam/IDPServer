# Document Lifecycle Traceability Matrix

## 1. Purpose

Map lifecycle-related requirements to the work packages that consume them.

## 2. Requirement to Work Package Mapping

| Requirement ID | Requirement | Work Package |
|---|---|---|
| REQ-LIFECYCLE-001 | Document work inbox must surface BusinessStatus, assignment, source, and verification metadata alongside lifecycle fields. | [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md) |
| REQ-LIFECYCLE-002 | Processing status API must expose the canonical lifecycle contract. | [WP-007 Processing Status](../work-packages/WP-007-processing-status.md) |
| REQ-LIFECYCLE-003 | Classification viewer must reuse the shared lifecycle model. | [WP-008 Classification Viewer](../work-packages/WP-008-classification-viewer.md) |
| REQ-LIFECYCLE-004 | Extraction viewer must reuse the shared lifecycle model. | [WP-009 Extraction Viewer](../work-packages/WP-009-extraction-viewer.md) |
| REQ-LIFECYCLE-005 | Review and validation must transition documents from review to completion. | [WP-010 Review & Validation](../work-packages/WP-010-review-validation.md) |
| REQ-LIFECYCLE-006 | Document viewer must expose secure content, metadata, and highlights. | [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md) |
| REQ-LIFECYCLE-007 | Review workspace must aggregate document, lifecycle, classification, extraction, review, and viewer projections. | [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md) |

## 3. Traceability Notes

- WP-006 through WP-010 must reference [Document Lifecycle Model v1.0](document-lifecycle-model.md) instead of defining local status vocabularies.
- Any future work package that touches document state must reuse the same lifecycle terminology.
