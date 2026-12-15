# Integrations (REQ-INTEGRATIONS-001)

Spec format: leaf-v3
Specification ID: S-009
Domain: integrations
Repository: server
Work item: IDP-273473
Status: IMPLEMENTED

Source and destination connectors for Bold IDP. Authored against the requirement document at `docs/requirements/Integrations-Requirements.md`.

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
- Batch upload registers every accepted file and reports a per-file outcome; one bad file does not fail the batch
- Mobile upload links are tenant-bound, time-limited, upload-only, revocable, and audited
- Storage sources support scheduled and on-demand pull with an incremental cursor
- SFTP enforces host-key verification by default; disabling it requires an explicit audited override

### Destinations
- Delivery is triggered only when the document's `DocumentStatus` is `Completed` and its `ReviewStatus` is `Approved`
- Every delivery attempt records document ID, connector ID, payload reference, attempt number, transport status, response code, latency, timestamp and error detail
- Failed deliveries retry with exponential backoff and a configurable maximum attempt count; exhausted attempts enter a dead-letter state
- Operators can manually retry a failed or dead-lettered delivery
- Payload shape is defined by a declarative field mapping; no per-tenant custom code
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
- Secrets are encrypted at rest and stored separately from connector records
- Connectors reference secrets by environment-variable name rather than embedding values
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
