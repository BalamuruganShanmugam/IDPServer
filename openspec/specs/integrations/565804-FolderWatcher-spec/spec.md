# S-009D Client Watched Folders (local folder)

Spec format: leaf-v3
Specification ID: S-009D
Domain: integrations
Repository: client (server counterpart: bold-idp-server `openspec/specs/integrations/S-009D/spec.md`)
Work item: IDP-0000 (placeholder)
Status: IMPLEMENTED (v1). Mockup: `watched-folder-template.html`
Version: 1.0
Depends on: S-009D server API, S-009C client patterns

## 1. Scope
- Route `/integrations/watched-folders`, linked from the Integrations Sources card ("Open Watched folders").
- List: name and path, file types / pattern / subfolders / schedule, after import and failure folder, status, last checked, files today; actions Check again (Needs attention only), Edit, Pause/Resume, Delete.
- Banner when a folder needs attention. Note when the server has no allowed roots ("Watched folders are not configured on the server").
- **Folder activity** table: the folder rows of the shared Source activity log (`GET /source-activity`).
- Add/Edit dialog per the mockup: Name; Folder path with **Browse…** (allowed roots only); Include subfolders; File types (PDF, JPG, PNG, default all); File name pattern; Wait until unchanged (10/30/60/120 s); After import Move to Processed (default) or Delete; Processed folder (only for Move); Failed folder; Retries (1/3/5); Schedule (1/5/15/60 min); Start importing after saving (add only); Test connection; Save.
- Client validation mirrors the server: name, path inside an allowed root, at least one type, single-name Processed/Failed folders that differ. Server field errors shown in the dialog.
- Flag `VITE_BOLD_IDP_WATCHED_FOLDERS_ENABLED` (on unless `false`).

## 2. Acceptance criteria
- AC-UI-01 List shows status pills and the attention banner; Check again calls the API.
- AC-UI-02 Browse shows only folders under the allowed roots and fills the path.
- AC-UI-03 A path outside the allowed roots shows "This folder is outside the allowed folders." and sends nothing.
- AC-UI-04 Processed folder field shows only for Move.
- AC-UI-05 Saving with no file type selected is blocked.
- AC-UI-06 Test connection lists each check.
- AC-UI-07 Folder activity shows the rows of watched folders only.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-0000 | 2026-11-24 | Draft spec and mockup for review | n/a (no code) |
| IDP-0000 | 2026-11-24 | v0.2: PDF, JPG, PNG only; no network share option | n/a (no code) |
| IDP-0000 | 2026-11-24 | v1.0: implemented `/integrations/watched-folders` page, add/edit dialog with Browse and Test folder, hooks, API, flag, Integrations card link, tests | Run locally: `npm run lint`, `npm run typecheck`, `npm test` |
| T-002 | 2026-11-23 | S-009-IMPL watched folders client screens, rules, API client, dialog, and tests | All integration tests pass |
