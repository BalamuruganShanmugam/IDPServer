# S-009C Email Sources (server)

Spec format: leaf-v3
Specification ID: S-009C
Domain: integrations
Repository: server (client counterpart: bold-idp `openspec/specs/integrations/565804-EmailSources-spec/spec.md`)
Work item: IDP-273473
Status: IMPLEMENTED

Server-side email source connector for Microsoft 365 (Outlook), Gmail / Google Workspace and any IMAP server, polling mailboxes on a schedule and importing attachments into the document upload pipeline.

## Requirements

- **R1 API Endpoints:** `EmailSourcesController` (`api/v1/email-sources`) provides `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `POST /test`, `GET /folders`, `GET /settings`, `GET /activity`, `POST /{id}/pause`, `/resume`, `/poll-now`, `/reconnect`, and the sign-in routes `POST /oauth/{provider}/start`, `GET /oauth/{provider}/callback` (open), `GET /oauth/result`. `EmailIntakeController` (`/integrations/email`) is an earlier design without a client screen.
- **R2 Persistence & Multi-Tenancy:** Email sources are stored by `IEmailSourceRepository`: the database (`bold_entities`, kinds `email-source`, `mailbox-connection`, `email-import`), or memory when `Database:Provider` is `InMemory`. A shared lease (`intake-lock`) lets one server instance poll a source at a time. Tokens and IMAP passwords are encrypted in the connection store and never returned. An IMAP password may be `env:NAME`.
- **R3 Validation & After-Import Actions:** Validates source name, account, mailbox address (Microsoft 365), failure folder, and retry count (1, 3, or 5). Enforces valid after-import actions per unread setting (e.g., Gmail with Only unread off supports only Archive and Move to Trash).
- **R4 Polling & Intake:** Background polling checks enabled sources on their configured schedule, imports PDF/JPG/PNG attachments via `MediatorEmailAttachmentImporter` into the upload pipeline, records source activity, and moves/archives/deletes processed or failed emails (IMAP Delete moves the email to the server Trash/Bin rather than expunging it).
- **R5 Modes:** `Live` (real connectors) is the default and the only mode outside development. In development `EmailIntake:ConnectorMode` is `Fake`: sign-in and mailboxes are simulated and nothing leaves the server.
- **R6 IMAP:** SSL/TLS only, username and password, port 993 by default, polling from 1 minute. Loopback and link-local servers are always refused, private networks unless allowed by configuration. A test always needs the password again, and a saved password is never used for a changed server or user.
- **R7 Instances:** the poll lock is in the database. Retry state, activity and pending sign-ins are in memory, so still run one instance.
- **R8 Small images** under 10 KB are skipped.

## Acceptance Criteria

- `POST /api/v1/email-sources` creates a tenant-scoped email source and returns `201 Created`.
- `POST /api/v1/email-sources/test` returns connectivity check results without persisting.
- `GET /api/v1/email-sources/folders` returns mailbox folders/labels for a signed-in account.
- Invalid configuration returns `400 Bad Request` with field-level validation errors.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Created server S-009C spec replacing client spec copy | All |
| 2026-12-15 | IDP-0011 | BUG-0011 | bugfix | Graph folder listing follows @odata.nextLink; move-after-import and MoveAsync create a missing folder/label first | Behaviour |
| 2026-12-16 | TASK-0007 | TASK-0007 | bugfix | IMAP Delete Email moves the processed email to the server Trash/Bin (SpecialFolder.Trash, fallback to a Trash folder) instead of flagging \Deleted and expunging | Behaviour |
| 2026-12-16 | IDP-0006 | TASK-0006 | bugfix | Small images (inline or not) skipped under the size limit; REST destination always dispatches POST | Behaviour |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | IMAP, routes, storage, modes and single-instance limit corrected. Checked against the code at 6f0fd84. Tests NOT RUN | R1, R2, R5 to R8, Acceptance Criteria |
| 2026-12-24 | not assigned | not assigned | feature | Email, folder and SFTP sources, mailbox sign-ins and import ledgers are stored in the database (no migration); file storage and `EmailIntake:Storage:*` removed; one poll per source across instances (closes SG-05). Tests NOT RUN | R2 |
| 2026-12-24 | not assigned | not assigned | feature | Real mailboxes (`Live`) are the default; `Fake` is honoured only in development. `MailboxModeTests` NOT RUN | R5 |
