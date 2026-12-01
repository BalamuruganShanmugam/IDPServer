# Extraction Review Flow

## 1. Purpose

Describe the handoff from extraction viewing to the future Review & Validation workflow.

## 2. Flow

Repository → Status → Classification → Extraction → Review & Validation → Completed

## 3. Handoff Rules

- Extraction data is read-only in WP-009.
- Low-confidence extraction fields should be visually surfaced but not edited yet.
- DocumentStatus and CurrentStage must continue to come from the shared lifecycle model.
- Review actions belong to WP-010.

## 4. Expected Lifecycle Transition

The extraction viewer may surface a document in any of these states:

- ExtractionProcessing
- ExtractionCompleted
- ValidationRequired
- Approved

When review is needed, the future transition should be represented by:

- ExtractionCompleted → ValidationRequired or ReviewRequired, depending on workflow policy

## 5. Audit Boundary

Viewing extraction results is an auditable read operation.

Editing extraction fields is not allowed until WP-010.
