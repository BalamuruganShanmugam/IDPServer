# WP-010 Review & Validation Server Prompt

Build the server-side review and validation workflow for the Bold IDP platform.

## Required Outcomes

- add the review workspace endpoint
- add field update, save, approve, and reject endpoints
- store review assignment and review field state
- enforce reviewer, approver, and admin access
- record auditable review actions
- update the shared lifecycle model for review routing

## Suggested Server Surfaces

- GET /api/v1/documents/{documentId}/review
- POST /api/v1/documents/{documentId}/review/fields
- POST /api/v1/documents/{documentId}/review/save
- POST /api/v1/documents/{documentId}/review/approve
- POST /api/v1/documents/{documentId}/review/reject

## Workflow Notes

- review begins from the extraction-completed document state
- field edits must preserve original values
- approval must transition the document to completion
- rejection must route the document back to reprocessing
