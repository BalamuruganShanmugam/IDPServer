# S-009C Email Sources (server)

Spec format: leaf-v3
Specification ID: S-009C
Domain: integrations
Repository: server (client counterpart: bold-idp `openspec/specs/integrations/565804-EmailSources-spec/spec.md`)
Work item: IDP-273473
Status: IMPLEMENTED

Server-side email source connector for Microsoft 365 (Outlook) and Gmail / Google Workspace, polling mailboxes on a schedule and importing attachments into the document upload pipeline.

## Requirements

- **R1 API Endpoints:** `EmailSourcesController` (`api/v1/email-sources`) provides `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `POST /test`, `POST /folders`, plus OAuth/reconnect and pause/resume actions. `EmailIntakeController` provides legacy/intake endpoints (`test`, `folders`, state transitions).
- **R2 Persistence & Multi-Tenancy:** Email sources are stored in `IntegrationSource` scoped by `ITenantProvider` (ST-001). Credentials/tokens are handled by `MailboxOAuthService` and never returned in DTOs.
- **R3 Validation & After-Import Actions:** Validates source name, account, mailbox address (Microsoft 365), failure folder, and retry count (1, 3, or 5). Enforces valid after-import actions per unread setting (e.g., Gmail with Only unread off supports only Archive and Move to Trash).
- **R4 Polling & Intake:** Background polling checks enabled sources on their configured schedule, imports PDF/JPG/PNG attachments via `MediatorEmailAttachmentImporter` into the upload pipeline, records source activity, and moves/archives/deletes processed or failed emails (IMAP Delete moves the email to the server Trash/Bin rather than expunging it).

## Acceptance Criteria

- `POST /api/v1/email-sources` creates a tenant-scoped email source and returns `201 Created`.
- `POST /api/v1/email-sources/test` returns connectivity check results without persisting.
- `POST /api/v1/email-sources/folders` returns mailbox folders/labels for a signed-in account.
- Invalid configuration returns `400 Bad Request` with field-level validation errors.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Created server S-009C spec replacing client spec copy | All |
| 2026-12-15 | IDP-0011 | BUG-0011 | bugfix | Graph folder listing follows @odata.nextLink; move-after-import and MoveAsync create a missing folder/label first | Behaviour |
| 2026-12-16 | TASK-0007 | TASK-0007 | bugfix | IMAP Delete Email moves the processed email to the server Trash/Bin (SpecialFolder.Trash, fallback to a Trash folder) instead of flagging \Deleted and expunging | Behaviour |
| 2026-12-16 | IDP-0006 | TASK-0006 | bugfix | Small images (inline or not) skipped under the size limit; REST destination always dispatches POST | Behaviour |
