# S-009D Watched Folders (server)

Spec format: leaf-v3
Specification ID: S-009D
Domain: integrations
Repository: server (client counterpart: bold-idp `openspec/specs/integrations/565804-FolderWatcher-spec/spec.md`)
Work item: IDP-273473
Status: IMPLEMENTED

Server-side watched folder connector that monitors configured local/network directories within allowed roots and imports stable files into the document upload pipeline.

## Requirements

- **R1 API Endpoints:** `FolderSourcesController` provides CRUD, `test` connection, `browse` (allowed roots only), pause/resume, and check-again endpoints, plus shared source activity logging (`GET /source-activity`).
- **R2 Security & Allowed Roots:** Folder paths must resolve inside configured allowed roots; paths outside allowed roots are rejected with a validation error.
- **R3 File Filtering & Stability:** Filters by file types (PDF, JPG, PNG), optional file name pattern, subfolder inclusion, and wait-until-unchanged stability window (10/30/60/120 s).
- **R4 After-Import & Failure Handling:** Moves processed files to `Processed` folder or deletes them; moves failed files to `Failed` folder with configurable retries (1, 3, or 5).

- **R5 Storage:** the database (`bold_entities`, kind `folder-source`), or memory when `Database:Provider` is `InMemory`.
- **R6 Limits:** `FolderIntake:MaxFileSizeMb` 100, `MaxFilesPerScan` 200, tick 30 s. The scheduler runs only when `FolderIntake:AllowedRoots` has entries. The upload API allows 50 MB, so larger files can enter only through a folder.

## Acceptance Criteria

- `browse` returns only directories under configured allowed roots.
- Creating or testing a folder source outside allowed roots is rejected with `400 Bad Request`.
- Stable matching files are imported into the document upload pipeline and recorded in source activity.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Created server S-009D spec replacing client spec copy | All |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | Storage and limits added. Checked against the code at 6f0fd84. Tests NOT RUN | R5, R6 |
| 2026-12-24 | not assigned | not assigned | feature | Email, folder and SFTP sources, mailbox sign-ins and import ledgers are stored in the database (no migration); file storage and `EmailIntake:Storage:*` removed; one poll per source across instances (closes SG-05). Tests NOT RUN | R5 |
