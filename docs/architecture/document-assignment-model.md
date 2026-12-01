# Document Assignment Model

## 1. Purpose

Define the assignment model used by the enterprise work inbox and review workspace.

## 2. Core Model

Required assignment properties:

- AssignedUserId
- AssignedUserName
- AssignedDate
- AssignmentStatus

## 3. Repository Projection

The repository must expose assignment data through AssignedTo.

AssignedTo should be a user-facing projection of the current assignment, typically derived from AssignedUserName.

## 4. Workflow Rules

- unassigned items may appear in the inbox without an owner
- assigned items must preserve the assigned user across repository, workspace, and audit views
- assignment changes must be auditable
- assignment state must not weaken tenant boundaries or document access rules

## 5. Review Queue Relationship

Assignment is a queue-management concern as well as a review-workspace concern.

The model must support:

- assigning a document to a reviewer
- reassigning a document to another reviewer
- showing the current assignee in the work inbox
- reflecting assignment state inside the review workspace

## 6. Traceability

- [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md)
- [WP-010 Review & Validation](../work-packages/WP-010-review-validation.md)