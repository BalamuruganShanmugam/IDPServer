# Repository Document Investigation Workspace (server)

Spec format: leaf-v3
Specification ID: S-002R
Domain: repository-investigation
Repository: server
Work item: IDP-273473
Status: IMPLEMENTED

Extends `DocumentsController` (`/api/v1/documents`) for repository document investigation without parallel APIs or dependencies on Review endpoints.

## Requirements

- **R1** `GET /api/v1/documents/{id}/download` (alias of file download) returns the document binary for the caller's tenant.
- **R2** Document details, summary, lifecycle, permissions, and review info endpoints under `DocumentsController`.
- **R3** Extracted fields with bounding boxes, canonical history, CSV/JSON export, and server-side search filters.
- **R4** Repository endpoints must not depend on Review endpoints; all queries enforce tenant isolation (`TenantGuard.EnsureTenant`).
- **R5** Permanent delete: `DELETE /api/v1/documents/{id}` and `POST /api/v1/documents/delete` (`{ documentIds }`, at most 500), policy `Documents.Upload` (TenantAdmin, DocumentProcessor). Removes the document record, its extractions and reviews, then its stored file. Keeps the review audit (append-only, signed), export and delivery history. Skips, with a reason, documents still processing (Uploaded, Processing), being reviewed (an InReview review), or not in the caller's tenant (reported as not found). Writes one admin audit event `Document Deleted` (category `Document`) per deleted document; a file that could not be removed is reported in `filesNotRemoved` and in the event's details.

## Acceptance Criteria

- `GET /api/v1/documents/{id}/download` returns the document file with tenant isolation.
- Repository investigation endpoints return details, fields with bounding boxes, history, and CSV/JSON exports without calling Review endpoints.
- Deleting a finished document removes it from every list and its stored file; the single-document endpoint answers 404 for an unknown or other-tenant id and 409 with the reason for a document still processing or being reviewed; the many-documents endpoint answers 200 with `deleted`, `skipped` (`documentId`, `reason`) and `filesNotRemoved`, or 400 for an empty or over-500 selection.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 with numbered requirements, acceptance criteria, and implementation log | All |
| 2026-12-16 | — | IDP-<ID> | feature | Permanent document delete (single and many) with skip reasons, admin audit event and stored-file removal | Requirements (R5), Acceptance Criteria |
