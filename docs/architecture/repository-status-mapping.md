# Repository Status Mapping

## 1. Purpose

Define how technical lifecycle stages are translated into business-facing repository statuses.

The repository must expose BusinessStatus instead of the raw processing stage.

## 2. Mapping Rules

| CurrentStage | BusinessStatus |
|---|---|
| Registered | Processing |
| Queued | Processing |
| OCRProcessing | Processing |
| ClassificationCompleted | Processing |
| ExtractionCompleted | NeedsReview |
| ValidationRequired | NeedsReview |
| Approved | Completed |
| Completed | Completed |
| Failed | Failed |

## 3. Behavior Rules

- the mapping must be deterministic and shared across repository and dashboard projections
- repository rows must not emit technical stage names as the primary business state
- RequiresReview must be derived from the mapped business status and review routing state
- confidence values may influence sorting and visual emphasis but must not change the canonical mapping table

## 4. Recommended Repository Fields

The repository projection should include:

- BusinessStatus
- Confidence
- Source
- AssignedTo
- ReceivedAt
- Priority
- RequiresReview

## 5. Traceability

- [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md)
- [WP-007 Processing Status](../work-packages/WP-007-processing-status.md)
- [Document Lifecycle Model v1.0](document-lifecycle-model.md)