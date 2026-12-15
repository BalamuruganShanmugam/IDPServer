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

## Acceptance Criteria

- `GET /api/v1/documents/{id}/download` returns the document file with tenant isolation.
- Repository investigation endpoints return details, fields with bounding boxes, history, and CSV/JSON exports without calling Review endpoints.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 with numbered requirements, acceptance criteria, and implementation log | All |
