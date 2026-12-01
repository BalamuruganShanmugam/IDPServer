# WP-013 Integration Connectors

## 1. Purpose

Deliver the 16 concrete connector adapters required by REQ-INTEGRATIONS-001 — 11 input methods and 5 output methods — on top of the framework delivered in WP-012.

Each connector is an independent vertical slice with its own acceptance gate. The framework must not be modified to accommodate a connector; a connector that cannot be expressed by the framework contracts is a framework defect and must be raised as such.

## 2. Requirements

Implements:

- `docs/requirements/Integrations-Requirements.md` — Sections 5, 6 and 14
- `openspec/specs/integrations/spec.md` — Sources and Destinations sections

Depends on:

- `docs/work-packages/WP-012-integration-framework.md` (connector contracts, job envelope, secret store, HTTP factory)
- `docs/harness/Phase-1-Core-IDP-Harness.md` §5.1 Document Ingestion, §5.9 Enterprise Integration

## 3. Connector Inventory

### 3.1 Input Methods — Sources

| # | Connector ID | Display name | Priority | Stage | Slice |
|---|---|---|---|---|---|
| 1 | `web-upload` | Web Upload | Must | 1 | C-S01 |
| 2 | `batch-upload` | Batch Upload | Must | 1 | C-S02 |
| 3 | `mobile-upload` | Mobile Upload | Must | 1 | C-S03 |
| 4 | `shared-folder` | Shared Folder | Must | 2 | C-S04 |
| 5 | `network-drive` | Network Drive | Must | 2 | C-S05 |
| 6 | `sftp` | SFTP | Must | 2 | C-S06 |
| 7 | `azure-blob` | Azure Blob Storage | Must | 2 | C-S07 |
| 8 | `amazon-s3` | Amazon S3 | Must | 2 | C-S08 |
| 9 | `sharepoint` | SharePoint | Must | 3 | C-S09 |
| 10 | `onedrive` | OneDrive | Must | 3 | C-S10 |
| 11 | `google-drive` | Google Drive | Must | 3 | C-S11 |

### 3.2 Output Methods — Destinations

| # | Connector ID | Display name | Priority | Stage | Slice |
|---|---|---|---|---|---|
| 1 | `rest-api` | REST API | Must | 1 | C-D01 |
| 2 | `webhook` | Webhooks | Must | 4 | C-D02 |
| 3 | `sql-database` | Databases | Must | 4 | C-D03 |
| 4 | `data-lake` | Data Lakes | Must | 4 | C-D04 |
| 5 | `analytics-platform` | Analytics Platforms | Must | 4 | C-D05 |

## 4. Slice Specifications

### 4.1 C-S01 — Web Upload

**Scope.** Re-express the existing `POST /api/v1/documents/upload` as a connector front door.

**Configuration.** None beyond the existing form fields.

**Acceptance criteria.**

- [ ] The existing route and response shape are unchanged
- [ ] An optional `sourceConnectorId` attributes the upload to a named source
- [ ] `files[]` is accepted alongside the single `Document` field; the response carries one result row per submitted file
- [ ] A per-file size limit and a maximum file count are configurable and enforced
- [ ] Upload metadata (date, source, name, size, uploaded by, tenant) is captured
- [ ] The existing upload integration tests remain green

### 4.2 C-S02 — Batch Upload

**Scope.** Multi-file registration with a per-file outcome report.

**Configuration.** `maxFiles` (default 100), `maxFileSizeBytes`, `allowZipExpansion` (default false), `dryRun` (default false).

**Acceptance criteria.**

- [ ] Every accepted file is registered as an independent document
- [ ] The response contains one outcome row per submitted file with `accepted` and, when applicable, a reason
- [ ] One invalid file does not fail the batch
- [ ] A batch job id is returned and a CSV outcome report is downloadable
- [ ] Zip expansion rejects path-traversal entries and enforces per-entry size limits
- [ ] Dry-run validates and reports without registering documents

### 4.3 C-S03 — Mobile Upload

**Scope.** Tenant-bound, time-limited, upload-only links.

**Configuration.** `maxUses`, `expiresInMinutes`, `maxFileSizeBytes`, `boundSupplier` (optional).

**Acceptance criteria.**

- [ ] An issued link permits upload only and grants no read, review or administrative access
- [ ] Expiry, use-count exhaustion and revocation all reject further uploads
- [ ] A successful mobile upload registers a document with `SourceKind = MobileUpload`
- [ ] Issuing, using and revoking a link are audited with the actor and bound identity
- [ ] The public upload route is reachable without a platform session but validates the link token on every call

### 4.4 C-S04 — Shared Folder

**Scope.** UNC path ingestion with a file-move policy.

**Configuration.** `rootPath` (UNC), `includeSubfolders`, `moveToProcessed` (bool), `processedFolder`, `errorFolder`, `scheduleMinutes`.

**Acceptance criteria.**

- [ ] A path outside `rootPath` is rejected (path-traversal guard)
- [ ] After successful ingestion the file is moved to `processedFolder` when `moveToProcessed` is true
- [ ] A file that fails ingestion is moved to `errorFolder` when configured
- [ ] Re-running a sync does not re-ingest an already-processed file
- [ ] The connector runs under a service identity with access limited to the configured path

### 4.5 C-S05 — Network Drive

**Scope.** SMB/CIFS ingestion with explicit or integrated credentials.

**Configuration.** `host`, `share`, `path`, `credentialMode` (`Integrated` | `Explicit`), `maxDepth`, `scheduleMinutes`.

**Acceptance criteria.**

- [ ] Both credential modes authenticate successfully in the target environment
- [ ] Recursive traversal respects `maxDepth`
- [ ] File-type, size and traversal rules match the shared-folder connector
- [ ] An unreachable host is reported as a network failure, distinct from an empty folder
- [ ] This slice reuses the SMB implementation of C-S04 behind a distinct connector ID and configuration schema

### 4.6 C-S06 — SFTP

**Scope.** SFTP/SSH ingestion with host-key verification.

**Configuration.** `host`, `port`, `username`, `authMethod` (`PrivateKey` | `Password`), `secretVariableName`, `knownHostFingerprint`, `moveAfterIngest`, `scheduleMinutes`.

**Acceptance criteria.**

- [ ] Private-key authentication works with a passphrase supplied by an environment-variable reference
- [ ] A host-key mismatch fails the connection and surfaces the expected and actual fingerprints
- [ ] Host-key verification cannot be disabled without an explicit audited tenant-admin override
- [ ] The incremental cursor prevents re-ingesting an unchanged file
- [ ] Passwords and private keys never appear in logs, responses or audit records

### 4.7 C-S07 — Azure Blob Storage

**Scope.** Blob container ingestion with managed identity preferred.

**Configuration.** `account`, `container`, `prefix`, `pollIntervalMinutes`, `useEventGrid` (bool).

**Acceptance criteria.**

- [ ] Managed-identity and service-principal authentication both work
- [ ] The blob ETag participates in the idempotency key
- [ ] A polling trigger and an Event Grid trigger both produce ingestion
- [ ] Key Vault references resolve for credentials where configured

### 4.8 C-S08 — Amazon S3

**Scope.** S3 bucket ingestion with IAM role preferred.

**Configuration.** `bucket`, `prefix`, `region`, `objectFilters`, `pollIntervalMinutes`, `useEventBridge` (bool).

**Acceptance criteria.**

- [ ] IAM-role and access-key authentication both work
- [ ] The object ETag and version id participate in the idempotency key
- [ ] A polling trigger and an EventBridge trigger both produce ingestion
- [ ] SSE-S3 and SSE-KMS objects are read transparently

### 4.9 C-S09 — SharePoint

**Scope.** SharePoint site/drive ingestion via Microsoft Graph.

**Configuration.** `siteId`, `folderPath`, `includeSubfolders`, `scheduleMinutes`, `authMode` (`Application` | `Delegated`).

**Acceptance criteria.**

- [ ] Application-permission and delegated-permission modes both authenticate in a real tenant
- [ ] Incremental sync uses the item `lastModifiedDateTime` cursor
- [ ] The SharePoint item id is stored as `SourceExternalId`
- [ ] A change-notification trigger is available in addition to scheduled polling
- [ ] A file whose type is outside the validation whitelist is skipped and reported in the sync run

### 4.10 C-S10 — OneDrive

**Scope.** OneDrive business/personal drive ingestion via Microsoft Graph.

**Configuration.** `driveId`, `folderPath`, `authMode`, `scheduleMinutes`.

**Acceptance criteria.**

- [ ] The connector reuses the Microsoft identity foundation of C-S09
- [ ] Incremental sync uses the Graph delta-token mechanism
- [ ] The Graph item id is stored as `SourceExternalId`
- [ ] Business-to-Business shared supplier folders can be ingested

### 4.11 C-S11 — Google Drive

**Scope.** Google Drive folder ingestion via OAuth 2.0.

**Configuration.** `driveId`, `folderId`, `authMode` (`ServiceAccount` | `AuthorizationCode`), `secretVariableName`, `scheduleMinutes`.

**Acceptance criteria.**

- [ ] Service-account and authorization-code modes both authenticate
- [ ] A service account's JSON key is referenced by environment-variable name and never stored inline in a connector record
- [ ] Incremental sync uses the Drive change-list cursor
- [ ] The Drive file id is stored as `SourceExternalId`

### 4.12 C-D01 — REST API Destination

**Scope.** HTTPS push of the approved payload to a configured endpoint.

**Configuration.** `url`, `method` (default `POST`), `authType` (`None` | `Bearer` | `Basic` | `ApiKey`), `secretVariableName`, `customHeaders`, `timeoutSeconds`, `mapping`.

**Acceptance criteria.**

- [ ] Every delivery carries an `Idempotency-Key` derived from document ID, connector ID and mapping version
- [ ] Every delivery carries the platform correlation ID
- [ ] `2xx` is success; `429` and `5xx` are retryable; other `4xx` are permanent failures
- [ ] `Retry-After` is honoured on `429`
- [ ] The last response status and a redacted, truncated body are visible in the delivery log

### 4.13 C-D02 — Webhook Destination

**Scope.** Signed event callbacks.

**Configuration.** `url`, `secretVariableName`, `eventTypes`, `timeoutSeconds`, `mapping`.

**Acceptance criteria.**

- [ ] Every delivery is signed with HMAC-SHA256 over the raw body
- [ ] The signature, timestamp and event type are published in the documented headers
- [ ] A stable event id is present so a consumer can deduplicate
- [ ] Plain-HTTP endpoints are rejected unless explicitly overridden by a tenant administrator with an audit reason
- [ ] Secret rotation supports an overlap window so in-flight deliveries verify against both keys

### 4.14 C-D03 — Database Destination

**Scope.** SQL Server and PostgreSQL upserts.

**Configuration.** `provider`, `connectionStringVariableName`, `schema`, `table`, `naturalKeyColumns`, `columnMappings`, `tenantColumn`.

**Acceptance criteria.**

- [ ] SQL Server and PostgreSQL are both supported and tested
- [ ] Every statement is parameterised; no value is concatenated into SQL text
- [ ] The tenant column is mandatory and auto-populated on every write
- [ ] The write is idempotent — a retry updates rather than duplicates
- [ ] The write runs inside a transaction and rolls back on failure
- [ ] A dry-run mode renders the SQL and parameter set without executing it

### 4.15 C-D04 — Data Lake Destination

**Scope.** Parquet/JSON object writes to a lake location.

**Configuration.** `provider` (`S3` | `Adls`), `bucketOrContainer`, `pathTemplate`, `format` (`Parquet` | `Json`), `partitionColumns`, `encryption`.

**Acceptance criteria.**

- [ ] The path template resolves with tenant, document type, year, month and document ID placeholders
- [ ] Writes are atomic — a temporary key is promoted, so a partial write is never visible
- [ ] Partition columns are applied as configured
- [ ] AES-256 server-side encryption is applied and confirmed in the write result
- [ ] The destination runs against an existing local lake-compatible endpoint in the test environment

### 4.16 C-D05 — Analytics Platform Destination

**Scope.** Batch delivery of the approved dataset to an analytics target.

**Configuration.** `adapter`, `target`, `secretVariableName`, `columnMappings`, `coercions`, `maxBatchSize`, `flushIntervalMinutes`, `rejectUnmappedMandatory`.

**Acceptance criteria.**

- [ ] A batch flushes on either the size or the interval boundary
- [ ] Column mappings apply explicit type coercion and surface unmapped mandatory fields
- [ ] A batch manifest records batch ID, document count, schema version and checksum
- [ ] A per-target reconciliation view reports documents delivered against documents expected
- [ ] The adapter contract is generic; vendor-specific behaviour lives in an adapter, not in the connector

## 5. Cross-Cutting Acceptance Criteria

- [ ] Every connector registers through the framework catalog without modifying the framework
- [ ] Every connector passes a connector integration test that ingests one document or delivers one payload
- [ ] Every connector exposes health, last success, last error and connection-test behaviour
- [ ] No connector leaks a secret into a log, an API response, an audit record or the source tree
- [ ] Every connector respects tenant scoping on both configuration and data
- [ ] The dependency vulnerability gate passes for every connector package introduced

## 6. Testing Plan

| Suite | Coverage |
|---|---|
| `tests/BoldIdp.UnitTests/Integrations/Connectors/{ConnectorId}/` | Configuration validation, cursor and idempotency logic, mapping projection, retry classification |
| `tests/BoldIdp.IntegrationTests/Integrations/Connectors/{ConnectorId}/` | One end-to-end ingest or delivery against a test double or local emulator |
| `tests/BoldIdp.ArchitectureTests/` | Domain vendor ban remains green after each connector is added |

Connector tests are skipped with an explicit `NOT RUN` marker when the target system is unavailable in the environment; a skipped suite is never recorded as a pass.

## 7. Dependencies

| Dependency | Reason |
|---|---|
| WP-012 Integration Framework | Connector contracts, job envelope, secret store, HTTP factory |
| `Microsoft.Graph` SDK | SharePoint and OneDrive |
| `Google.Apis.Drive` or equivalent | Google Drive |
| `Azure.Storage.Blobs` | Azure Blob Storage |
| `AWSSDK.S3` | Amazon S3 |
| `SSH.NET` or equivalent | SFTP |
| SMB client library | Shared folder and network drive |
| `Npgsql` / `Microsoft.Data.SqlClient` | Database destination |
| `Parquet.Net` or equivalent | Data lake destination |

Each new package passes the dependency vulnerability scan before merge.

> **Assembly-ban caveat.** The domain architecture test bans assemblies by name prefix. `Azure.Storage.Blobs` and `Microsoft.Data.SqlClient` are caught by the `Azure` prefix, but **`AWSSDK.*` assemblies are not caught by the `Amazon` prefix**. T-208 (Amazon S3) must first extend the banned list in `tests/BoldIdp.ArchitectureTests/ArchitectureRulesTests.cs` with `AWSSDK`, otherwise an AWS SDK reference could enter `BoldIdp.Domain` undetected.

## 8. Risks

| ID | Risk | Mitigation |
|---|---|---|
| WP13-R1 | SMB and SFTP cannot be validated in the build environment | Validate in a target-environment stage; record `NOT RUN` in CI |
| WP13-R2 | OAuth consent for Graph and Google requires tenant-admin action | Stage 3 begins only after consent is obtained |
| WP13-R3 | Analytics adapters expand scope quickly | Deliver the generic adapter contract and one reference adapter; vendor adapters are separate tasks |
| WP13-R4 | Connector-specific logic leaks into the domain layer | The architecture test bans vendor assemblies from `BoldIdp.Domain`; run it per connector |

## 9. Log

| Date | Change | Author |
|---|---|---|
| 2026-11-05 | Initial work package authored from REQ-INTEGRATIONS-001 | Bold Create Agent |
