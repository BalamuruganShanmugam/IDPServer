# Integrations (REQ-INTEGRATIONS-001)

Spec format: leaf-v3
Specification ID: S-009
Domain: integrations
Repository: server
Work item: IDP-273473
Status: PARTLY IMPLEMENTED (see Current Implementation)

Source and destination connectors for Bold IDP. Authored against the requirement document at `docs/requirements/Integrations-Requirements.md`.

## Current Implementation (read this first)

| Area | State | Leaf |
|---|---|---|
| Web and batch upload | built | SV-DOCUMENTS |
| Email, watched folders, REST API, SFTP | built | S-009C, S-009D, S-009E, S-009F |
| REST, database and SFTP destinations, environment variables, delivery, retry | built | SV-EXPORT |
| Mobile upload; SharePoint, OneDrive, Google Drive, S3, Azure Blob and network drive as polled sources | not built | |
| Webhooks with signature, data lake, analytics destinations | not built | |

Requirements below that the code does not meet:
- There is no connector registry, capability descriptor or configuration schema version. Each connector has its own controller and rules.
- Destinations are saved without a prior "enabled after test" step; REST and SFTP are checked while saving.
- Retry has no exponential backoff: three attempts at the scheduler interval, then FailedPermanent. There is no separate dead-letter state for deliveries.
- Permissions are `Integrations.Read` and `Integrations.Manage` only.
- Configuration changes are not audited, except for REST API sources (SG-12).
- Automatic approval also triggers a delivery, so `ReviewStatus` Approved is not always present.

Earlier designs that still have routes but no client screen: `/integrations/sources`, `/integrations/email`, `/onedrive`. Do not extend them.

Source rows of email, folders and SFTP are stored in the database (in memory only when `Database:Provider` is `InMemory`) and share one activity log, which is in memory.

## Scope

- 11 input methods: web upload, batch upload, mobile upload, SharePoint, OneDrive, Google Drive, shared folder, network drive, SFTP, Azure Blob Storage, Amazon S3
- 5 output methods: REST APIs, webhooks, databases, data lakes, analytics platforms
- Integrations administration API under `/api/v1/integrations/**`
- Integrations administration UI (Sources / Destinations / API clients / Environment variables)
- API client issuance, environment-variable (write-only secret) management
- Delivery audit trail, retry, dead-letter, manual replay, connector health

## Requirements

### Framework
- A source connector is registered with a stable connector ID, display name, category, configuration schema version and capability descriptor
- A destination connector is registered with a stable connector ID, display name, category, configuration schema version and capability descriptor
- Connections are tenant-scoped and uniquely named within a tenant
- A connection is created `Disabled` and becomes `Enabled` only after a successful connectivity test
- Disabling a connection stops new work and cancels in-flight schedules without deleting produced documents
- Configuration and credential changes are audit events
- Connector-specific types live in `BoldIdp.Infrastructure`; `BoldIdp.Domain` references only connector-agnostic abstractions. The architecture test bans assemblies whose names begin with `Syncfusion`, `Azure`, `Abbyy`, `Google`, `Amazon`, `BoldIdp.Infrastructure` or `BoldIdp.Application` from the domain, and that banned list is extended with `AWSSDK`

### Sources
- Every ingested document records source connector ID, source kind, external ID, location and retrieval timestamp
- Source ingestion runs as a background job; the triggering request returns `202 Accepted` with a job ID
- Re-ingesting the same external document does not create a duplicate document
- A source failure never changes the pipeline state of already-registered documents
- Web upload preserves the existing `POST /api/v1/documents/upload` contract and adds optional source attribution
- The uploader of a web upload is always the signed-in user; a user ID sent in the form is ignored
- Batch upload registers every accepted file and reports a per-file outcome; one bad file does not fail the batch
- Mobile upload links are tenant-bound, time-limited, upload-only, revocable, and audited
- Storage sources support scheduled and on-demand pull with an incremental cursor
- SFTP enforces host-key verification by default; disabling it requires an explicit audited override. (SFTP sources: optional by user decision, see S-009F. SFTP destinations: always, see Destinations)

### Destinations
- Delivery is triggered only when the document's `DocumentStatus` is `Completed` and its `ReviewStatus` is `Approved`
- Every delivery attempt records document ID, connector ID, payload reference, attempt number, transport status, response code, latency, timestamp and error detail
- Failed deliveries retry with exponential backoff and a configurable maximum attempt count; exhausted attempts enter a dead-letter state
- Operators can manually retry a failed or dead-lettered delivery
- Every saved destination gets its own export of each approved document, at most one per document and destination (unique index), for reviewed and auto-approved documents alike
- A paused destination's exports wait as `Pending` and are sent once after it is resumed
- Deleting a destination stops the exports that wait for it: `FailedPermanent` with the reason "Destination was deleted", without using an attempt. They are never sent to another address (not to a schema's own API address either) and a retry is refused (409). An export being sent at that moment finishes, but is not tried again. `GET /integrations/destinations/{id}/waiting-exports` returns how many would stop, for the confirmation
- Deleting a document stops its waiting exports the same way, with the reason "Document was deleted": without using an attempt, never sent, and a retry is refused (409, no Retry button). An export being sent at that moment finishes, but is not tried again. What was delivered before stays at the destination
- An export that cannot be built is recorded as `FailedPermanent` with its reason; a retry that fails again returns that reason (409), never a success
- The document list and the document page carry the document's export status (`export`), for everyone who may see the document; the exports themselves still need `Review.Read`. The latest export of each destination counts. An error without a destination counts until a later export replaces it. A deleted destination does not count, unless the document has no other The document page reads it from `GET /documents/{id}/workspace` (`metadata.export`).
  - Anything still being sent: `Exporting`. All delivered: `Exported`. Some delivered, the rest failed or paused: `PartlyExported`. None delivered and at least one paused: `Waiting`. All failed: `ExportFailed`. No export: `NotExported`
  - The counts (delivered, failed, paused, sending, total) come with it, and a failure is shown whatever the status is. `canRetry` is true when a failed export can be sent again
  - `GET /documents/{id}/export-status` is unchanged: the status of the document's most urgent current export
- The document page (`GET /documents/{id}/extraction`) shows each line item in its own row. A table column is stored as one field per row with the same name, so the order of the fields decides the row; it is stored in `bold_document_extraction_fields.field_order`
  - Rows stored before that column existed have no order (null) and none is made up for them. A document with a review takes the order of the saved review; one without (approved automatically) is ordered by the place on the page: page, top to bottom, left to right. Without a place on the page the order is not known
  - After a person approved the document the page shows only the approved values, including rows and fields the reviewer added or removed. Before that it shows the extracted values
  - Exports are not affected: they were always built from the review or from the extraction in memory, which keep their order, and past exports are not changed
- The preview of a destination offers approved documents, approved by a person (the approved values) or automatically (the extracted values, as their export uses): the newest 20 of each schema, only of the schemas the caller may see. It shows the payload the export sends. The wizard shows the newest one of the chosen schema; choosing another document in the wizard was removed by 569109
- Deliveries and export details show the destination's name, or "Deleted destination"
- Payload shape is defined by a declarative field mapping; no per-tenant custom code
- Each export saves the destination's field mapping of its schema when it is created, and every attempt uses that saved mapping. Renaming a schema field therefore never changes an export that is waiting or is retried: it keeps the old names. An export created before 0001 gets its mapping saved when the next schema change is applied, before the destination changes
- After a REST or SFTP field is renamed in the schema, new exports use the new name. A name a person chose for the field stays. A rename no longer adds the old name to the mapping; names added by earlier versions stay until a person changes them
- SFTP destinations always check the server's host key (SHA-256), before the password or key is sent. It is saved as `hostKeyFingerprint` in the destination's configuration; it is public, not a secret
  - New destination or changed host or port: a person must accept the key first. Test, sample and save answer with the server's key and send no password until it is accepted
  - Saved destination without a key (created before 0001): the key is recorded at the first connection that signs in (delivery, test of the saved destination or a save at the same address), marked `hostKeyRecordedAutomatically`, and shown as "Recorded automatically, please confirm". It is checked from then on, confirmed or not
  - A different key stops the connection. The export fails and says so, with both keys; it can be retried after a person accepted the new key
- REST destinations never follow a redirect: not when delivering, testing the connection or requesting an OAuth token. The answer 3xx is an error that names the new site and asks for the final address
- Database columns after a field is renamed: by default the field keeps writing to its old column. The schema change preview offers to rename the column too, and it is renamed only when the person ticks it for that destination. It is offered only when Bold IDP manages the table, the column still has the field's old name, no other schema of the destination writes to the table, and the new name is free. Any other table is never changed. It needs Integrations.Manage as well as Schema.Manage
- After a column is renamed, the destination and its exports that are not delivered yet write to the new column. If the rename fails, everything keeps the old column and the person is told
- Exports and renames of a database destination never overlap. A rename waits up to 30 seconds for running exports; if they take longer, nothing is renamed and the person is told. An export that meets a rename waits up to 30 seconds, then reads the column names again before it writes; if the rename takes longer, the export is tried again later. The lock is kept in the destination's own database (a PostgreSQL advisory lock or a SQL Server application lock, per database schema), so it also works with several servers. The same holds for tables and columns renamed on the destination screen, and exports still on their way follow those names too
- Line-item tables without a setting of their own (the schema was never opened in the destination, or the table was added later) are saved with each new export, and written into the destination's settings when a rename touches them. They keep their table and columns, and the rename question lists their columns together with those of the main table. Settings of versions before schema mappings share one mapping for all schemas and are not covered
- A field renamed before Bold IDP created its table: the table is created with the new column name, without asking, because there is no column or data to move. Exports still waiting create the same column. If the tables cannot be read, the old name is kept
- When a person changes a destination's mapping by hand, its exports that failed for good take the corrected mapping, so Retry can deliver them. Waiting exports keep theirs. Fields the payload still has under an old name keep their saved rule
- Payloads are redacted of unmapped secrets and personal data
- Destination delivery never mutates the document's processing state
- REST deliveries carry an `Idempotency-Key` and a correlation ID
- Webhook deliveries are HMAC-SHA256 signed and carry a stable event ID
- Database deliveries use parameterised SQL, enforce tenant filtering and upsert on a natural key
- Data-lake deliveries write atomically to a configurable path template
- Analytics deliveries emit a batch manifest for reconciliation

### Configuration, credentials and tenancy
- Connector configuration is validated against a versioned schema; unknown fields are rejected
- Secrets are never returned by any read API; only a masked fingerprint is exposed
- Source and destination responses blank every stored password, key and token (including custom header values) in `configurationJson` and list the saved ones in `savedSecrets`, for every role. `env:NAME` references are names and stay visible
- A secret sent blank on save or test keeps the saved one. For an unsaved test, sample or table check the client names the destination in `destinationId`. A saved secret is never used for a changed host, URL, port or user name (sources, SFTP sources and destinations): save, test, sample and table checks answer 400 and ask for it again. It is not reused after the authentication method changes, and a new key drops the saved passphrase
- The saved AI key (typed or `env:NAME`) belongs to the provider and server URL it was saved for. After either changes, save, test and model list answer 400 and ask for the key again, or for its removal. A trailing slash or host letter case is not a change
- An `env:NAME` secret of a saved source or destination is also bound to its address and user name. Sent unchanged with a changed address, it is refused with the same 400 unless the request has `secretsEnteredAgain: true`, which the client sends only after the user chose the secret again (save, unsaved test, sample and table checks)
- SFTP sources and destinations never connect to a private address (10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7), also not through a host name, unless the exact `name:port` is in the server setting `Sftp:AllowedPrivateServers`. Every address of the name is checked and one refused address refuses the server; the connection then goes to a checked address. Loopback, link-local, metadata, multicast and reserved addresses are never allowed, even when listed. Applies to save, test, sample, delivery and polling. An invalid entry stops the API at start. See `docs/integrations/sftp-private-servers.md`
- REST destinations follow the same address rules as SFTP, for the endpoint, the OAuth token URL and a schema's own API address, on save, test, sample and delivery. Private servers are listed as `name:port` in their own setting, `Rest:AllowedPrivateServers` (an entry for SFTP does not open REST). The address is checked when the connection is made and the connection goes to the checked address. When the server uses an outgoing proxy, the proxy looks the name up and connects, so it must enforce its own rules for names it alone can resolve. What an upgrade blocks: `docs/integrations/rest-private-servers.md`
- A password or token inside a stored URL is shown as `***` and kept while the URL is unchanged
- Every GET endpoint of integration sources and destinations, including a destination's inbox, requires `Integrations.Read` (403 otherwise); changes also require `Integrations.Manage`
- **Destination secrets are encrypted (2026-12-30; ends the accepted risk of 2026-12-22):** a password, key or token typed into a destination is encrypted in `configuration_json` with `Integrations:SecretEncryptionKey`; the other settings stay readable. Destinations saved in plain text before are encrypted at the first start. A secret that cannot be decrypted (another key) is kept and never sent; the destination fails until the key is back or the secret is entered again
- **Known issue, waiting for a security decision (2026-12-22):** a password or key typed into a source of the general source list (`/integrations/sources`: OneDrive, SharePoint, Google Drive, Amazon S3, Azure Blob, shared folder, network drive, Salesforce, Dropbox, and REST or SFTP sources created there) is stored in plain text in `configuration_json`. The current web app has no page that opens these forms; they can be created through the API. The SFTP, Email and REST API source pages are not affected: they encrypt their secrets. Do not change this before the decision
- Encrypted at rest: environment variables, SFTP source secrets, mailbox tokens, API source signing secrets and the saved AI key
- The API does not start outside local development (environment `Development` or `Testing`) without `Integrations:SecretEncryptionKey`. The fixed development key is never used there
- A connector can name an environment variable (`env:NAME`) instead of holding the secret itself; the value then stays encrypted
- **Known risk:** the check on a changed address protects only a saved source or destination. Anyone with `Integrations.Manage` can create a new destination that names any `env:NAME` of the tenant and any allowed address, and so send that secret to a server of their choice. Give `Integrations.Manage` only to people who may know every environment variable
- The environment-variable store is write-only from the client
- Every connector query is tenant-scoped
- A dedicated `IntegrationPermissions` class carries its own claim type and defines `Integration.Read`, `Integration.Manage`, `Integration.Test` and `Integration.Secret`, with one ASP.NET policy per permission; the placeholder authentication handler does not grant them by default

### Reliability and pipeline compatibility
- Source and destination work executes as background jobs with persisted status, attempt, error and next-attempt state
- The job envelope carries job type, tenant ID, payload and attempt count (the payload-free `Guid` contract is insufficient)
- Every connector exposes a health record with status, last-check time, last-success time and last-error summary
- Logs never contain secrets, tokens, passwords, private keys or full document payloads
- A connector-ingested document enters the identical processing pipeline as a browser upload
- The shared document lifecycle model is not modified; source metadata is additive on the live repository entity `BoldIdp.Domain.Documents.Document` and mirrored onto the legacy `DocumentContext`
- `IDocumentStorageService` supports a non-HTTP save path while retaining the existing upload overload
- Existing routes and request/response contracts remain unchanged

## Out of scope

- Real-time streaming ingestion
- Delivery that bypasses the human review gate
- Customer-specific connector forks
- Replacing the OCR or extraction engines
- A generic ETL or arbitrary data-movement engine

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 header and added implementation log | Header, Implementation Log |
| 2026-12-22 | T-SECRET-EXPOSURE | (pending) | bugfix | Reads of sources and destinations need Integrations.Read; stored secrets are never returned and are kept when sent blank, except for a changed address or user name | Configuration, credentials and tenancy |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | State per area, unmet requirements and earlier designs added. Checked against the code at 6f0fd84. Tests NOT RUN | Status, Current Implementation |
| 2026-12-22 | 0001 | (pending) | bugfix | One export per document and destination (was one per document, so a second destination's export was silently dropped); paused destinations hold exports of auto-approved documents too; a retry that fails again reports the reason; a document's export status shows a failed destination first; migration `ExportPerDestination` for both engines | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | Web uploads record the signed-in user; the `UserId` form field is no longer read | Sources |
| 2026-12-22 | 0001 | (pending) | bugfix | The saved AI key is never sent to a changed provider or server URL (save, test, model list) | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | bugfix | An `env:NAME` secret is not used for a changed address or user name until it is chosen again (`secretsEnteredAgain`) | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | feature | SFTP sources and destinations refuse private addresses, including through host names, unless listed in `Sftp:AllowedPrivateServers` | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | feature | New exports use a renamed field's new name; each export saves its mapping | Destinations |
| 2026-12-22 | 0001 | (pending) | feature | Rename a database column with its field, only in managed tables and only after the user confirms | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | REST destinations do not follow redirects and report them as an error | Destinations |
| 2026-12-22 | 0001 | (pending) | docs | Destination secrets are stored in plain text (accepted risk); `env:NAME` can be sent to any address by a user who manages integrations (known risk) | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | feature | SFTP destinations check the server's host key; existing ones record it at the first connection | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | A field renamed before its table exists gets a column with the new name | Destinations |
| 2026-12-22 | 0001 | (pending) | feature | REST destinations follow the SFTP address rules; private servers are listed in `Rest:AllowedPrivateServers` | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | docs | Plain-text source secrets recorded as a known issue waiting for a security decision | Configuration, credentials and tenancy |
| 2026-12-22 | 0001 | (pending) | bugfix | Exports waiting for a deleted destination stop with a clear reason, are never sent elsewhere and cannot be retried | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | The server sends each document's export status with the document (Exporting, Partly exported, Waiting, Exported, Export Failed) with counts; old failures no longer look not exported | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | Deliveries show the destination's name | Destinations |
| 2026-12-22 | 0001 | (pending) | bugfix | The document page mixed the values of line items between rows and showed the extracted values after approval. New column `field_order` (migration `ExtractionFieldOrder`, PostgreSQL and SQL Server); approved values are shown after approval | Documents |
| 2026-12-22 | 0001 | (pending) | bugfix | The destination preview offered no documents: it looked under a tenant id that documents do not use, and knew only reviewed ones. It now offers reviewed and auto-approved documents | Destinations |
| 2026-12-23 | 0001 | 0001 | bugfix | An export running while a column is renamed could add the old column again and split the data. Renames and exports of a database destination no longer overlap; exports on their way also follow a rename made on the destination screen. `ColumnRenameDatabaseTests` on PostgreSQL and SQL Server | Destinations |
| 2026-12-23 | 0001 | 0001 | bugfix | Line-item tables of a schema never opened in the destination silently got a second column after a rename. They are asked about like the main table | Destinations |
| 2026-12-23 | 0001 | 0001 | bugfix | Exports of a deleted document kept waiting and were sent later. They now stop with the document | Destinations |
| 2026-12-23 | 0001 | 0001 | bugfix | In Production the API started without an encryption key and failed with a 500 when the first secret was saved. It now refuses to start | Configuration, credentials and tenancy |
| 2026-12-30 | 0001 | (pending) | feature | Destination secrets are encrypted in the database; existing ones at the first start | Configuration, credentials and tenancy |
| 2026-12-31 | T-007 | not assigned | docs | Corrected from the code: reading destinations needs `Integrations.Read` and typed secrets are never returned (SG-20 was already fixed). No code change | Requirements not met |
