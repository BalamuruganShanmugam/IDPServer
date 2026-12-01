# Bold IDP — Integrations Requirements

**Document ID:** REQ-INTEGRATIONS-001
**Version:** 1.0
**Status:** Draft for Review
**Applies to:** Bold IDP Server (ASP.NET Core / .NET 10) + Bold IDP Client (React / TypeScript)
**Supersedes:** none
**Related:** `docs/brd/Business-Requirements.md`, `docs/hlr/Phase1-Core-IDP-HLR.md`, `docs/harness/Phase-1-Core-IDP-Harness.md`, `openspec/phase1/Phase-1-Core-IDP.md`

---

## 1. Executive Summary

Bold IDP currently accepts a single document at a time through one browser upload endpoint and processes it through OCR, classification, extraction, validation and human review. Documents enter the platform from exactly one place and results leave it from nowhere.

This requirement defines an **Integrations** capability that makes Bold IDP a two-way document platform:

- **Input** — documents may arrive from user channels (web, batch, mobile) and from storage platforms (SharePoint, OneDrive, Google Drive, shared folder, network drive, SFTP, Azure Blob Storage, Amazon S3).
- **Output** — approved, validated results may be delivered to REST APIs, webhooks, databases, data lakes and analytics platforms.

Every input and output method is a **connector**. Connectors share one configuration model, one credential model, one health model, one delivery model and one audit model, so that adding the eleventh source is a configuration change rather than a new feature.

**Scope of this document:** requirement and API-contract design only. Implementation is decomposed into work packages in `docs/work-packages/WP-012-integration-framework.md` and `docs/work-packages/WP-013-integration-connectors.md`.

---

## 2. Problem Statement

| Current state | Business impact |
|---|---|
| One upload route (`POST /api/v1/documents/upload`), one file per request | Operators cannot bulk-load a day's invoices; throughput is bounded by human upload speed |
| No external source connectors | Documents already in SharePoint, OneDrive, Google Drive, SFTP or cloud storage must be manually re-uploaded, duplicating data and breaking document lineage |
| No API client issuance | Suppliers and partner systems cannot submit documents programmatically; the `REST API` card in the Integrations UI has no backend to point at |
| No destination connectors | Approved data cannot leave the platform; every downstream system requires a bespoke export by an engineer |
| Source not recorded on the live repository entity (`BoldIdp.Domain.Documents.Document` has no source field); only the legacy aggregate `DocumentContext` carries a free-text `SourceSystem` string | Cannot filter, report, reconcile or audit by source on the read path |
| Storage abstraction is coupled to `IFormFile` (`IDocumentStorageService.SaveAsync(IFormFile, …)`) | Non-HTTP sources cannot be ingested without redesigning the storage boundary |
| No outbound HTTP client, no OAuth/token provider, no webhook delivery | No secure credential handling and no retry/dead-letter path for delivery failures |
| Background queue carries only a `Guid` (`IBackgroundJobQueue.QueueAsync(Guid, …)`) | Connector jobs cannot carry a type, tenant, payload or attempt count; the queue is an in-memory channel and loses work on restart |
| Integrations UI renders an `UnderDevelopment` placeholder | The screen exists in navigation (`SCR-013`) but delivers no capability |

---

## 3. Goals and Non-Goals

### 3.1 Goals

| ID | Goal |
|---|---|
| G1 | Accept documents from 3 user channels and 8 storage platforms through one uniform connector contract |
| G2 | Deliver approved results to 5 output categories through one uniform delivery contract |
| G3 | Provide a single **Integrations** administration surface (Sources / Destinations / API clients / Environment variables) in the React client |
| G4 | Never expose secrets: credentials are stored server-side, encrypted at rest, and are write-only from the client |
| G5 | Make every connector action observable: health status, last success, last error, delivery log, retry with manual replay |
| G6 | Preserve strict tenant isolation across every connector, configuration record and delivery attempt |
| G7 | Extend the API surface additively under `/api/v1/integrations/**` without changing any existing contract |
| G8 | Degrade safely: a failing connector must never block or corrupt the core processing pipeline |

### 3.2 Non-Goals

| ID | Non-Goal | Rationale |
|---|---|---|
| NG1 | Real-time streaming ingestion | Phase 1 is batch/file oriented; streaming is a later phase |
| NG2 | Bypassing the human review gate | Output delivery only fires on `DocumentStatus.Completed` documents whose `ReviewStatus` is `Approved` |
| NG3 | Customer-specific connector forks | Conflicts with BRD §6 (no customer-specific code forks) |
| NG4 | Replacing the OCR/extraction engines | Integration is ingress/egress around the existing pipeline |
| NG5 | Embedding credentials in source code or client bundles | Violates AGENTS.md directive 9 |
| NG6 | Building a generic ETL/orchestration engine | Bold IDP delivers document intelligence payloads, not arbitrary data movement |

---

## 4. Scope

### 4.1 In Scope

- Connector framework: source and destination abstractions, common lifecycle, common configuration and credential model
- 11 input methods (Section 5) and 5 output methods (Section 6)
- API client issuance and revocation (client-credentials + authorization-code flows)
- Environment variable (secret) management with write-only semantics
- Integrations administration API under `/api/v1/integrations`
- Integrations administration UI (Sources / Destinations / API clients / Environment variables)
- Delivery audit trail, retry, dead-letter and manual replay
- Health and connectivity checks per connector

### 4.2 Out of Scope

- Multi-tenant administration UI (the platform still resolves a single default tenant pending SDK-015)
- Connector marketplace / third-party plug-in loading
- Cross-connector transformation scripting (mapping is declarative, field-level)
- Replacing the existing `POST /api/v1/documents/upload` route (it remains and is re-expressed as the `WebUpload` connector's front door)

---

## 5. Input Methods (Sources)

### 5.1 Overview

| # | Method | Category | Connector ID | Pull / Push | Sync mode |
|---|---|---|---|---|---|
| 1 | Web Upload | User source | `web-upload` | Push (browser → API) | On-demand |
| 2 | Batch Upload | User source | `batch-upload` | Push (browser → API) | On-demand |
| 3 | Mobile Upload | User source | `mobile-upload` | Push (device → API) via issued link/token | On-demand |
| 4 | SharePoint | Storage source | `sharepoint` | Pull | Scheduled / on-demand |
| 5 | OneDrive | Storage source | `onedrive` | Pull | Scheduled / on-demand |
| 6 | Google Drive | Storage source | `google-drive` | Pull | Scheduled / on-demand |
| 7 | Shared Folder | Storage source | `shared-folder` | Pull (SMB/UNC) | Scheduled / on-demand |
| 8 | Network Drive | Storage source | `network-drive` | Pull (SMB/UNC) | Scheduled / on-demand |
| 9 | SFTP | Storage source | `sftp` | Pull (SFTP/SSH) | Scheduled / on-demand |
| 10 | Azure Blob Storage | Storage source | `azure-blob` | Pull | Scheduled / on-demand |
| 11 | Amazon S3 | Storage source | `amazon-s3` | Pull | Scheduled / on-demand |

### 5.2 Behavioural Requirements

#### 5.2.1 Common Source Behaviour (SRC-COMMON)

| ID | Requirement | Priority |
|---|---|---|
| SRC-C01 | Every source registers a `SourceConnector` with a stable connector ID, display name, category, configuration schema version and capability descriptor | Must |
| SRC-C02 | A source configuration record is tenant-scoped and uniquely named within its tenant | Must |
| SRC-C03 | A source is created in `Disabled` state and transitions to `Enabled` only after a successful connectivity test | Must |
| SRC-C04 | Disabling a source stops new ingests and cancels any in-flight schedule, without deleting produced documents | Must |
| SRC-C05 | Every ingested document records `SourceConnectorId`, `SourceKind`, `SourceExternalId`, `SourceLocation` and `SourceRetrievedAtUtc` | Must |
| SRC-C06 | Source ingestion runs as a background job; the HTTP request that triggers it returns `202 Accepted` with a job id | Must |
| SRC-C07 | Idempotency: re-ingesting the same external document must not create a duplicate document | Must |
| SRC-C08 | A source failure never changes the document pipeline state of already-registered documents | Must |
| SRC-C09 | The connector framework is extensible — adding a source must require no change to the core pipeline or the UI shell | Must |
| SRC-C10 | Source configuration and credential changes are audit events | Must |

#### 5.2.2 Web Upload (`web-upload`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-W01 | Reuse the existing contract `POST /api/v1/documents/upload` (`multipart/form-data`, field `Document`) as the canonical single-file web upload | Must |
| SRC-W02 | Extend the form with an optional `sourceConnectorId` so a browser upload can be attributed to a named source record | Must |
| SRC-W03 | Support multiple files in one request (`files[]`) with a documented maximum count and per-file size limit | Must |
| SRC-W04 | Apply the same validation pipeline to web upload as to every other source: file type whitelist, size limit, empty-file rejection, duplicate detection | Must |
| SRC-W05 | Return one result row per submitted file (accepted / rejected with reason) | Must |
| SRC-W06 | Capture upload metadata: upload date, upload source, file name, file size, uploaded by, tenant | Must |

#### 5.2.3 Batch Upload (`batch-upload`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-B01 | Accept a multi-file submission and register each file as an independent document | Must |
| SRC-B02 | Apply a configurable per-request maximum file count (default 100) and per-file size limit | Must |
| SRC-B03 | Support folder/zip upload expansion with path-traversal rejection and per-entry size limits | Should |
| SRC-B04 | Return a batch job id plus a per-file outcome report downloadable as CSV | Must |
| SRC-B05 | Partial failure is allowed and must be reported per file; one bad file must not fail the batch | Must |
| SRC-B06 | Support a dry-run mode that validates without registering documents | Should |

#### 5.2.4 Mobile Upload (`mobile-upload`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-M01 | Issue a time-limited, scoped upload link or token bound to one tenant and optionally to one supplier/partner | Must |
| SRC-M02 | The issued link permits upload only — it must not grant read, review or administrative access | Must |
| SRC-M03 | Enforce maximum link lifetime, maximum uses and maximum file size | Must |
| SRC-M04 | Revoke a link immediately; in-flight uploads after revocation are rejected | Must |
| SRC-M05 | Record the issuing user, the bound identity and every use of the link in the audit trail | Must |
| SRC-M06 | Support device camera capture by accepting image content types already permitted by the upload validator | Should |

#### 5.2.5 SharePoint (`sharepoint`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-SP01 | Authenticate via Microsoft Graph using OAuth 2.0 (client credentials for application permissions, or delegated auth-code for user consent) | Must |
| SRC-SP02 | Configure a site/drive id and a target folder path | Must |
| SRC-SP03 | Enumerate child items of the configured folder and ingest supported file types | Must |
| SRC-SP04 | Support incremental sync using the item's `lastModifiedDateTime` cursor to avoid re-ingesting unchanged files | Must |
| SRC-SP05 | Record the SharePoint item id as `SourceExternalId` for idempotency and deep linking | Must |
| SRC-SP06 | Support change notifications (webhook subscription) as an optional trigger in addition to scheduled polling | Should |
| SRC-SP07 | Use application-only permissions by default; delegated permissions require explicit tenant-admin consent | Must |

#### 5.2.6 OneDrive (`onedrive`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-OD01 | Authenticate via Microsoft Graph OAuth 2.0; share the Microsoft identity platform foundation with SharePoint | Must |
| SRC-OD02 | Configure drive id (business or personal) and target folder path | Must |
| SRC-OD03 | Support incremental sync using the Graph delta-token mechanism | Must |
| SRC-OD04 | Record the Graph item id as `SourceExternalId` | Must |
| SRC-OD05 | Support Business-to-Business sharing for external supplier folders | Should |

#### 5.2.7 Google Drive (`google-drive`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-GD01 | Authenticate via Google OAuth 2.0 (service account with domain-wide delegation, or OAuth 2.0 authorization code) | Must |
| SRC-GD02 | Configure a shared drive id and a target folder id | Must |
| SRC-GD03 | Enumerate folder children and ingest supported file types | Must |
| SRC-GD04 | Support incremental sync using the Drive `startPageToken`/change-list cursor | Must |
| SRC-GD05 | Record the Drive file id as `SourceExternalId` | Must |
| SRC-GD06 | Support a service-account connector with a JSON key reference stored as an environment variable, never inline | Must |

#### 5.2.8 Shared Folder (`shared-folder`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-SF01 | Read from a UNC path (Windows-style `\\server\share\folder`) mounted into the service host | Must |
| SRC-SF02 | Reject paths that escape the configured root (path-traversal guard), matching the existing local-storage guard pattern | Must |
| SRC-SF03 | Support a file-move policy: after successful ingestion, move the file to a configured `processed` sub-folder, with an optional error sub-folder | Must |
| SRC-SF04 | Detect and skip files already ingested using a content hash plus path+mtime cursor | Must |
| SRC-SF05 | Run the connector under a service identity with read (and optional write) rights only on the configured path | Must |

#### 5.2.9 Network Drive (`network-drive`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-ND01 | Read from an enterprise network share using SMB/CIFS with configurable host, share and path | Must |
| SRC-ND02 | Support credential modes: integrated (service identity), or explicit domain user + password / stored secret | Must |
| SRC-ND03 | Support recursive folder traversal with a configurable depth limit | Must |
| SRC-ND04 | Apply the same path-traversal, file-type and size rules as Shared Folder | Must |
| SRC-ND05 | Detect unreachable hosts and distinguish network failure from empty folder in the health status | Must |

#### 5.2.10 SFTP (`sftp`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-FT01 | Connect over SFTP/SSH using host, port, username and private key or password | Must |
| SRC-FT02 | Support private-key authentication with a passphrase reference stored as an environment variable; support host-key verification with a configurable known-hosts fingerprint | Must |
| SRC-FT03 | Support optional file move/delete after successful ingestion | Should |
| SRC-FT04 | Enforce host-key verification by default; disabling it requires an explicit, audited tenant-admin override | Must |
| SRC-FT05 | Support scheduled polling with an incremental cursor (name + size + mtime) | Must |

#### 5.2.11 Azure Blob Storage (`azure-blob`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-AB01 | Read from an Azure Storage blob container using managed identity (preferred) or a service-principal credential | Must |
| SRC-AB02 | Configure account, container, optional prefix path and polling interval | Must |
| SRC-AB03 | Support polling for new blobs and Azure Event Grid / Event Hubs notification triggers | Should |
| SRC-AB04 | Use the blob's ETag as part of the idempotency key | Must |
| SRC-AB05 | Support Azure Key Vault references for credentials | Should |

#### 5.2.12 Amazon S3 (`amazon-s3`)

| ID | Requirement | Priority |
|---|---|---|
| SRC-S301 | Read from an S3 bucket and prefix using an IAM role (preferred) or access-key/secret-key credential | Must |
| SRC-S302 | Configure bucket, prefix, region and optional object filters | Must |
| SRC-S303 | Support polling for new objects and Amazon S3 EventBridge notification triggers | Should |
| SRC-S304 | Use the object's ETag and version id as part of the idempotency key | Must |
| SRC-S305 | Support server-side encrypted objects transparently (SSE-S3 / SSE-KMS) | Must |

---

## 6. Output Methods (Destinations)

### 6.1 Overview

| # | Method | Connector ID | Delivery trigger | Transport | Idempotency |
|---|---|---|---|---|---|
| 1 | REST APIs | `rest-api` | On approval | HTTPS `POST` | Idempotency-Key header |
| 2 | Webhooks | `webhook` | On approval / on state change | HTTPS `POST` | Event id + signature |
| 3 | Databases | `sql-database` | On approval | ADO.NET provider | Natural key / upsert |
| 4 | Data Lakes | `data-lake` | On approval | Object storage write (S3 / ADLS / ABFS) | Object key + etag |
| 5 | Analytics Platforms | `analytics-platform` | On approval | Platform-native bulk/stream ingest | Batch marker + row key |

### 6.2 Behavioural Requirements

#### 6.2.1 Common Destination Behaviour (DST-COMMON)

| ID | Requirement | Priority |
|---|---|---|
| DST-C01 | Every destination registers a `DestinationConnector` with a stable connector ID, display name, category, configuration schema version and capability descriptor | Must |
| DST-C02 | A destination configuration is tenant-scoped and uniquely named within its tenant | Must |
| DST-C03 | A destination is created `Disabled` and becomes `Enabled` only after a successful connectivity test | Must |
| DST-C04 | Delivery is triggered only when the document's `DocumentStatus` is `Completed` **and** its `ReviewStatus` is `Approved` — never for `Failed`, `ReviewRequired` or `Ready` | Must |
| DST-C05 | Every delivery attempt is recorded with: document id, connector id, payload reference, attempt number, HTTP/transport status, response code, latency, timestamp and error detail | Must |
| DST-C06 | Failed deliveries retry with exponential backoff and a configurable maximum attempt count; exhausted attempts enter a dead-letter state visible to operators | Must |
| DST-C07 | Operators can trigger a manual retry for a failed or dead-lettered delivery | Must |
| DST-C08 | The payload schema per destination is defined by a declarative field mapping from the extraction result; no custom code is permitted per tenant | Must |
| DST-C09 | Payloads are redacted of secrets and personal data not explicitly mapped | Must |
| DST-C10 | Destination delivery must never mutate the document's processing state | Must |
| DST-C11 | A destination configuration change is an audit event | Must |
| DST-C12 | Delivery ordering is per-document and sequential; parallel delivery across documents is permitted | Must |

#### 6.2.2 REST API (`rest-api`)

| ID | Requirement | Priority |
|---|---|---|
| DST-R01 | Configure a target URL, method (`POST` default), authentication type, optional custom headers and a timeout | Must |
| DST-R02 | Support `None`, `Bearer` (static token / OAuth 2.0 client credentials), `Basic` and `API Key` (header or query) authentication | Must |
| DST-R03 | Send an `Idempotency-Key` header derived from document id + connector id + mapping version so retries cannot double-create records downstream | Must |
| DST-R04 | Send a correlation id header matching the platform correlation id for end-to-end traceability | Must |
| DST-R05 | Treat `2xx` as success; treat `429` and `5xx` as retryable; treat other `4xx` as permanent failure | Must |
| DST-R06 | Respect `Retry-After` on `429` | Should |
| DST-R07 | Expose the last response status and body (truncated and redacted) in the delivery log for troubleshooting | Must |

#### 6.2.3 Webhooks (`webhook`)

| ID | Requirement | Priority |
|---|---|---|
| DST-W01 | Configure an HTTPS endpoint URL and a signing secret (stored as an environment variable) | Must |
| DST-W02 | Sign every delivery with HMAC-SHA256 over the raw body; publish the signature and timestamp in standard headers (`X-BoldIdp-Signature`, `X-BoldIdp-Timestamp`, `X-BoldIdp-Event`) | Must |
| DST-W03 | Emit a stable `event id` per delivery attempt so consumers can deduplicate | Must |
| DST-W04 | Support event-type filtering (approved, completed, failed, status-changed) | Must |
| DST-W05 | Support per-endpoint secret rotation with overlap so in-flight deliveries verify against both keys | Should |
| DST-W06 | Apply a delivery timeout (default 30 s) and never wait synchronously inside a request thread | Must |
| DST-W07 | Reject plain-HTTP endpoints unless explicitly overridden by a tenant administrator with an audit reason | Must |

#### 6.2.4 Databases (`sql-database`)

| ID | Requirement | Priority |
|---|---|---|
| DST-D01 | Support SQL Server and PostgreSQL targets through ADO.NET providers | Must |
| DST-D02 | Require an explicit target table and a declarative column mapping from extraction fields | Must |
| DST-D03 | Apply tenant filtering on every write (tenant id column is mandatory and auto-populated) | Must |
| DST-D04 | Use parameterised SQL exclusively — no string-concatenated values | Must |
| DST-D05 | Use an upsert on a configured natural key so retries are idempotent | Must |
| DST-D06 | Run writes inside a transaction and roll back on failure | Must |
| DST-D07 | Store the connection string as an environment variable; never persist it in plain configuration | Must |
| DST-D08 | Support a dry-run mode that renders the SQL and parameter set without executing it | Should |

#### 6.2.5 Data Lakes (`data-lake`)

| ID | Requirement | Priority |
|---|---|---|
| DST-L01 | Write approved results as Parquet or JSON objects to a data-lake location (Amazon S3, Azure Data Lake Storage / ABFS, or a compatible object store) | Must |
| DST-L02 | Support a configurable path template with placeholders, e.g. `tenant/{tenantId}/documentType/{documentType}/year={yyyy}/month={mm}/{documentId}.parquet` | Must |
| DST-L03 | Write atomically (temp key then promote) so a partial write is never visible to a consumer | Must |
| DST-L04 | Support optional partition columns (tenant, document type, classification, business date) | Must |
| DST-L05 | Support AES-256 server-side encryption, and customer-managed keys where the platform provides them | Must |
| DST-L06 | Support a configurable retention/archival policy class and lifecycle tagging | Should |

#### 6.2.6 Analytics Platforms (`analytics-platform`)

| ID | Requirement | Priority |
|---|---|---|
| DST-A01 | Support a configurable analytics target that receives the approved dataset as a batch or stream | Must |
| DST-A02 | Default target set: a warehouse/database ingestion endpoint (Snowflake, BigQuery or equivalent connector) reached through a documented, versioned adapter contract | Must |
| DST-A03 | Support column mapping with type coercion (string, number, date, boolean) and an explicit reject policy for unmapped mandatory fields | Must |
| DST-A04 | Write a batch manifest recording batch id, document count, schema version and checksum for reconciliation | Must |
| DST-A05 | Support a maximum batch size and a flush interval; flush on either boundary | Must |
| DST-A06 | Provide a per-target reconciliation view (documents delivered vs. documents expected) | Should |

---

## 7. Cross-Cutting Requirements

### 7.1 Configuration and Credential Model

| ID | Requirement | Priority |
|---|---|---|
| CFG-01 | Connector configuration is validated against a versioned schema before the record is accepted; unknown fields are rejected | Must |
| CFG-02 | Secrets are never returned by any read API. The client can write a secret and observe only a masked fingerprint | Must |
| CFG-03 | Secrets are encrypted at rest using a platform-managed key; the key is never stored alongside the secret | Must |
| CFG-04 | Secrets are referenced by name from the environment-variable store, so rotating a secret does not require re-saving every connector that uses it | Must |
| CFG-05 | A connector holds either an inline secret reference or a named environment-variable reference — never a raw secret value in the connector record | Must |
| CFG-06 | The environment-variable store is write-only from the client: create, rotate, delete and metadata are supported; read-back of the value is not | Must |
| CFG-07 | Every configuration mutation is versioned and recorded in the audit trail with before/after metadata (values redacted) | Must |
| CFG-08 | Connector configuration is environment-specific; no production secret is ever committed to the repository | Must |

### 7.2 Tenancy and Authorization

| ID | Requirement | Priority |
|---|---|---|
| TEN-01 | Every connector configuration, delivery attempt and credential record carries a tenant id resolved through `ITenantProvider` | Must |
| TEN-02 | All queries filter by tenant before any predicate; no cross-tenant read is possible through any route | Must |
| TEN-03 | Introduce a dedicated `IntegrationPermissions` class with its own claim type, following the `SchemaPermissions` pattern rather than extending `ReviewPermissions` (whose `All` set is granted wholesale by the placeholder authentication handler). Values follow the existing `Area.Action` convention: `Integration.Read`, `Integration.Manage`, `Integration.Test`, `Integration.Secret`. The ASP.NET policy name equals the permission value | Must |
| TEN-04 | Read routes require `Integration.Read`; configuration mutation requires `Integration.Manage`; connectivity test requires `Integration.Test`; secret creation requires `Integration.Secret` | Must |
| TEN-05 | Secret mutation requires a tenant-administrator role in addition to the permission | Must |
| TEN-06 | Mobile upload links are tenant-bound and carry no read/review privilege | Must |
| TEN-07 | The placeholder authentication handler is extended to carry the integration permission claim, and stops granting integration permissions by default. Until this lands, a route protected only by an integration permission cannot be shown to return `403` | Must |

### 7.3 Reliability, Observability and Audit

| ID | Requirement | Priority |
|---|---|---|
| REL-01 | Source ingestion and destination delivery both execute as background jobs with persisted state (status, attempt, error, next attempt) | Must |
| REL-02 | The existing `IBackgroundJobQueue` (payload-free `Guid`) is insufficient; a typed job envelope carrying job type, tenant id, payload and attempt count is introduced. The current implementation is an unbounded, non-durable `Channel<Guid>` registered as the only production adapter — it is retained only as a development adapter and a durable adapter is required before connectors are enabled in production | Must |
| REL-03 | Retry uses exponential backoff with jitter and a configurable maximum attempt count | Must |
| REL-04 | Exhausted jobs enter a dead-letter state that operators can inspect and replay | Must |
| REL-05 | Every connector exposes a health record: `Healthy`, `Degraded`, `Failed`, `Disabled`, or `Unknown`, with last-check time, last-success time and last-error summary | Must |
| REL-06 | Health checks are on-demand or scheduled and are rate-limited to protect the external system | Must |
| REL-07 | All connector activity is audit-logged with correlation id, actor, action, target and outcome | Must |
| REL-08 | Logs never contain secrets, tokens, passwords, private keys or full document payloads | Must |
| REL-09 | Delivery logs and audit records are exportable for compliance reporting | Must |
| REL-10 | Metrics are emitted for documents ingested per source, deliveries attempted/succeeded/failed per destination, and retry/dead-letter counts | Must |

### 7.4 Processing-Pipeline Compatibility

| ID | Requirement | Priority |
|---|---|---|
| PIPE-01 | A connector-ingested document enters the identical pipeline as a browser upload: registration → queue → OCR → classification → extraction → validation → review/approval | Must |
| PIPE-02 | The shared lifecycle model is not modified; source metadata is additive | Must |
| PIPE-03 | `SourceSystem` free-text is replaced by a controlled `SourceKind` value plus `SourceConnectorId`; existing reads of `SourceSystem` keep working via a compatibility projection | Must |
| PIPE-04 | `IDocumentStorageService` is generalised so a non-HTTP source can persist a document; the HTTP-shaped `IFormFile` overload is retained for the existing upload route | Must |
| PIPE-05 | A document registered by a connector passes through the same upload validation pipeline (file-type whitelist, content-type whitelist, non-empty content) and the same review-routing rules as a browser upload. Where the browser path lacks a control — file-size limit, duplicate detection, malware scanning — the connector path must not be stricter nor looser; the control is introduced once and applied to both paths | Must |
| PIPE-06 | Existing routes, request/response shapes and the existing upload contract remain unchanged | Must |

---

## 8. Proposed Web Requests (API Contract)

### 8.1 Conventions

- All routes are versioned: `/api/v1/integrations/**`. Every controller carries `[ApiVersion("1.0")]` and the route template `api/v{version:apiVersion}/integrations`, matching `DocumentsController` and `SchemaPackagesController`.
- Responses use the standard `ApiResponse<T>` envelope (`Succeeded`, `Message`, `CorrelationId`, `Data`, `Errors`).
- **Exception — the existing upload route.** `POST /api/v1/documents/upload` returns the bare `UploadDocumentResponse` record, not the `ApiResponse<T>` envelope. That contract is preserved unchanged. Any new or re-expressed upload shape that introduces multi-file results must either keep the bare record or be delivered behind a new, separately versioned route; it must not silently change the existing response type.
- Mutations that change server state return `201 Created` (create), `200 OK` (update) or `204 No Content` (delete).
- Long-running operations return `202 Accepted` with a job reference.
- All routes require authentication; permissions per Section 7.2.
- Errors return deterministic, client-safe messages; validation failures map to `400` with the `Errors` collection populated.

### 8.2 Source Endpoints

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `/api/v1/integrations/sources` | `Integration.Read` | List configured sources (paged, filter by `kind`, `status`) |
| `GET` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Read` | Get one source configuration (secrets redacted) |
| `GET` | `/api/v1/integrations/sources/catalog` | `Integration.Read` | List supported source connector types and their configuration schemas |
| `POST` | `/api/v1/integrations/sources` | `Integration.Manage` | Create a source configuration (created `Disabled`) |
| `PUT` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Manage` | Update a source configuration |
| `DELETE` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Manage` | Delete a source configuration (documents are retained) |
| `POST` | `/api/v1/integrations/sources/{sourceId}/test` | `Integration.Test` | Run a connectivity test and return the outcome |
| `POST` | `/api/v1/integrations/sources/{sourceId}/enable` | `Integration.Manage` | Enable a source (requires a prior successful test) |
| `POST` | `/api/v1/integrations/sources/{sourceId}/disable` | `Integration.Manage` | Disable a source |
| `POST` | `/api/v1/integrations/sources/{sourceId}/sync` | `Integration.Manage` | Trigger an on-demand pull; returns `202` + job id |
| `GET` | `/api/v1/integrations/sources/{sourceId}/sync-runs` | `Integration.Read` | List recent sync runs and per-run item outcomes |
| `GET` | `/api/v1/integrations/sources/{sourceId}/health` | `Integration.Read` | Get the health record for a source |

### 8.3 Destination Endpoints

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `/api/v1/integrations/destinations` | `Integration.Read` | List configured destinations (paged, filter by `kind`, `status`) |
| `GET` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Read` | Get one destination configuration (secrets redacted) |
| `GET` | `/api/v1/integrations/destinations/catalog` | `Integration.Read` | List supported destination connector types and their configuration schemas |
| `POST` | `/api/v1/integrations/destinations` | `Integration.Manage` | Create a destination configuration (created `Disabled`) |
| `PUT` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Manage` | Update a destination configuration |
| `DELETE` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Manage` | Delete a destination configuration |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/test` | `Integration.Test` | Run a connectivity test and return the outcome |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/enable` | `Integration.Manage` | Enable a destination (requires a prior successful test) |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/disable` | `Integration.Manage` | Disable a destination |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/deliver` | `Integration.Manage` | Force a delivery attempt for a specific document |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/deliveries` | `Integration.Read` | List delivery attempts (filter by `status`, `documentId`) |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/deliveries/{deliveryId}` | `Integration.Read` | Get one delivery attempt with request/response detail (redacted) |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/deliveries/{deliveryId}/retry` | `Integration.Manage` | Manually retry a failed or dead-lettered delivery |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/health` | `Integration.Read` | Get the health record for a destination |

### 8.4 API Client Endpoints

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `/api/v1/integrations/api-clients` | `Integration.Read` | List API clients (secrets redacted) |
| `POST` | `/api/v1/integrations/api-clients` | `Integration.Manage` | Create an API client; the client secret is returned **once** at creation |
| `PUT` | `/api/v1/integrations/api-clients/{clientId}` | `Integration.Manage` | Update client metadata, scopes or token lifetime |
| `DELETE` | `/api/v1/integrations/api-clients/{clientId}` | `Integration.Manage` | Revoke an API client |
| `POST` | `/api/v1/integrations/api-clients/{clientId}/rotate-secret` | `Integration.Manage` | Rotate the client secret; the new secret is returned **once** |
| `POST` | `/api/v1/integrations/api-clients/{clientId}/test` | `Integration.Test` | Validate that a credential can obtain a token |

### 8.5 Environment Variable (Secret) Endpoints

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `/api/v1/integrations/environment-variables` | `Integration.Read` | List variable names, types and masked fingerprints (never values) |
| `GET` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Read` | Get one variable's metadata and masked fingerprint |
| `POST` | `/api/v1/integrations/environment-variables` | `Integration.Secret` | Create a variable; the value is accepted once and never returned |
| `PUT` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Secret` | Rotate a variable's value |
| `DELETE` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Secret` | Delete a variable (blocked while a connector references it) |

### 8.6 Mobile Upload Link Endpoints

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `POST` | `/api/v1/integrations/upload-links` | `Integration.Manage` | Issue a tenant-bound, time-limited upload link |
| `GET` | `/api/v1/integrations/upload-links` | `Integration.Read` | List issued links with usage counters and expiry |
| `DELETE` | `/api/v1/integrations/upload-links/{linkId}` | `Integration.Manage` | Revoke an issued link |
| `POST` | `/api/v1/integrations/upload-links/{linkId}/upload` | *(public, token-scoped)* | Accept a document from a mobile client using the link token |
| `GET` | `/api/v1/integrations/upload-links/{linkId}/upload` | *(public, token-scoped)* | Return link status and remaining allowance |

### 8.7 Contract Examples

**Create a source (SharePoint)**

```http
POST /api/v1/integrations/sources
Authorization: Bearer <token>
Content-Type: application/json
```

```json
{
  "name": "Finance SharePoint",
  "kind": "sharepoint",
  "configuration": {
    "siteId": "contoso.sharepoint.com,site-guid,web-guid",
    "folderPath": "/Shared Documents/Invoices",
    "includeSubfolders": true,
    "scheduleMinutes": 15
  },
  "credentials": {
    "secretVariableName": "SHAREPOINT_CLIENT_SECRET"
  }
}
```

```json
{
  "succeeded": true,
  "message": "Source created.",
  "correlationId": "01JQ8Z...",
  "data": {
    "sourceId": "3b7c1e4a-8d92-4f21-9f3e-7a1d5c9e2b40",
    "name": "Finance SharePoint",
    "kind": "sharepoint",
    "status": "Disabled",
    "secretFingerprint": "sha256:9f2c...e71a",
    "createdAtUtc": "2026-11-05T09:14:22Z"
  },
  "errors": []
}
```

**Enable a source after a successful test**

```http
POST /api/v1/integrations/sources/{sourceId}/enable
```

**Trigger a pull**

```http
POST /api/v1/integrations/sources/{sourceId}/sync
```

```json
{
  "succeeded": true,
  "message": "Sync queued.",
  "correlationId": "01JQ8Z...",
  "data": {
    "jobId": "7c1f4a10-9d23-4a88-b0e6-5c2f7a1d9e83",
    "status": "Queued"
  },
  "errors": []
}
```

**Create a destination (webhook)**

```http
POST /api/v1/integrations/destinations
```

```json
{
  "name": "ERP Approved Invoice Webhook",
  "kind": "webhook",
  "configuration": {
    "url": "https://erp.tenant.example/idp/events",
    "timeoutSeconds": 30,
    "eventTypes": ["document.approved", "document.completed"],
    "mapping": {
      "invoiceNumber": "extraction.invoiceNumber",
      "totalAmount": "extraction.totalAmount",
      "currency": "extraction.currency"
    }
  },
  "credentials": {
    "secretVariableName": "ERP_WEBHOOK_SIGNING_SECRET"
  }
}
```

**Retry a failed delivery**

```http
POST /api/v1/integrations/destinations/{destinationId}/deliveries/{deliveryId}/retry
```

```json
{
  "succeeded": true,
  "message": "Delivery queued for retry.",
  "correlationId": "01JQ8Z...",
  "data": {
    "deliveryId": "b2a9c7e4-6f13-4a55-9d20-8e4c1f6b3a77",
    "attempt": 3,
    "status": "Queued"
  },
  "errors": []
}
```

**Create an environment variable (write-only)**

```http
POST /api/v1/integrations/environment-variables
```

```json
{
  "name": "ERP_WEBHOOK_SIGNING_SECRET",
  "type": "secret",
  "value": "<supplied-once>",
  "description": "HMAC signing secret for the ERP webhook endpoint"
}
```

```json
{
  "succeeded": true,
  "message": "Variable stored.",
  "correlationId": "01JQ8Z...",
  "data": {
    "name": "ERP_WEBHOOK_SIGNING_SECRET",
    "type": "secret",
    "fingerprint": "sha256:4a1d...c93b",
    "updatedAtUtc": "2026-11-05T09:21:03Z"
  },
  "errors": []
}
```

> The `value` is accepted once and is never returned by any read route. Only `fingerprint` and `updatedAtUtc` are echoed.

---

## 9. User Interface Requirements

### 9.1 Screen Definition

The Integrations screen is already catalogued as **SCR-013 — Integrations** under the *Connect* navigation section, with the permission `Integration.Manage`. The route `/integrations` exists in the client and currently renders an `UnderDevelopment` placeholder; a matching mock implementation already exists at `src/modules/integrations/pages/IntegrationsPreview.tsx` and is the visual reference for this feature.

**Page chrome (fixed):**

- Page title: `Integrations`
- Page subtitle: `Connect where documents come from and where results go.`
- Tab bar: `Sources` · `Destinations` · `API clients` · `Environment variables`

### 9.2 Tab Requirements

#### Sources tab

- Card grid (`<div className="grid c3">`) — one card per configured source.
- Card content: connector display name, identifying detail (site id / folder path / bucket / host), status pill (`Active`, `Disabled`, `Degraded`, `Error`), last-sync time.
- Available actions: **Test connection**, **Sync now**, **Edit**, **Enable/Disable**, **Delete**.
- A **+ Add source** action opens a connector picker showing the 11 supported source types with their required configuration fields.
- A **Batch upload** action opens a multi-file picker and displays the per-file outcome report.
- A **Mobile upload link** action issues and displays a copyable, expiring link.

#### Destinations tab

- Card grid — one card per configured destination.
- Card content: connector display name, target detail, status pill, delivery counters (delivered / failed / dead-lettered), last delivery time.
- Available actions: **Test connection**, **Edit**, **Enable/Disable**, **Delete**, **View deliveries**.
- A **+ Add destination** action opens a connector picker showing the 5 supported destination types.
- The deliveries view is a table: document, status, attempt, response code, timestamp, error, **Retry** action.

#### API clients tab

- Table: Name, Client ID, Flow, Scopes, Token lifetime, Created, Status.
- Actions: **Create API client**, **Edit**, **Rotate secret**, **Revoke**.
- The client secret is displayed exactly once in a copyable panel after creation or rotation, with an explicit acknowledgement that it cannot be retrieved again.

#### Environment variables tab

- Table: Name, Type, Value (masked, e.g. `••••••••`), Description, Updated, Actions (**Edit** / **Rotate** / **Delete**).
- Actions: **Create variable**, **Rotate**, **Delete**.
- Deleting a variable that a connector references is blocked with a message naming the referencing connectors.

### 9.3 UI Standards

| ID | Requirement |
|---|---|
| UI-01 | Use the existing custom `.tabs` tab pattern (`role="tablist"`, `aria-selected`) used by `IntegrationsPreview.tsx`, `AdminPage.tsx` and `MonitorPreview.tsx` — not raw Syncfusion `TabComponent` |
| UI-02 | Use the existing `.card`, `.grid` + `.c3` (two sibling classes) and `.pill` classes from `src/styles/reference.css`; status pill variants `p-ok`, `p-warn`, `p-bad`, `p-n` map to Active / Degraded / Error / Disabled |
| UI-03 | Use the design tokens from `src/styles/reference.css` (`--accent #0565ff`, `--ok`, `--warn`, `--bad`, `--panel`, `--line`); do not introduce new hex values |
| UI-04 | Use Syncfusion EJ2 only where no wrapper exists, via the wrapper policy in `bold-idp` repo → `openspec/uiux/Syncfusion-Wrappers.md` |
| UI-05 | Use the shared fetch helpers in `src/services/apiClient.ts` (`requestJson`, `requestMultipart`) and add bearer authorization, which the shared client currently omits |
| UI-06 | Use TanStack Query for server state with query-key factories per the `*.queries.ts` convention |
| UI-07 | Do not render a secret value after it has been submitted — show the masked fingerprint only |
| UI-08 | Dark mode is supported through `:root[data-theme='dark']` token overrides |
| UI-09 | Every destructive action (delete, disable, revoke) requires a confirmation step naming the affected resource |
| UI-10 | The screen must be responsive down to 1024 px without horizontal scrolling of the card grid |

### 9.4 Client API Additions

New endpoints to be added to `src/services/apiRoutes.ts` under a lower-camelCase `integrations` endpoint group, matching the file's existing groups (`auth`, `tenant`, `documents`, `processing`, `review`, `analytics`, `admin`), plus a feature slice `src/features/integrations/` with `api/`, `queries/`, `models/`, `pages/`, `components/`, `types/`.

---

## 10. Architecture Impact

> **Repository scope note.** This document lives in the `bold-idp-server` repository. References to the React client (`src/**`, `openspec/uiux/**`, `package.json`) refer to the separate `bold-idp` repository and are marked accordingly. Client-side paths are written from the client repository root.

### 10.1 New Server Components

| Layer | Component | Responsibility |
|---|---|---|
| Domain | `IntegrationConnection` aggregate | A configured source or destination: id, tenant, kind, name, status, configuration (validated), secret reference, health snapshot |
| Domain | `IntegrationDelivery` entity | One delivery attempt against a destination |
| Domain | `IntegrationSyncRun` entity | One pull execution against a source |
| Domain | `ApiClient` aggregate | An issued client with scopes, flow and token lifetime |
| Domain | `EnvironmentVariable` aggregate | A named secret with a masked fingerprint |
| Application | `ISourceConnector` | `TestAsync`, `PullAsync` — the inbound contract |
| Application | `IDestinationConnector` | `TestAsync`, `DeliverAsync` — the outbound contract |
| Application | `IIntegrationJobQueue` | Typed, tenant-aware job envelope (type, tenant, payload, attempt) |
| Application | `IntegrationHealthService` | Health aggregation and rate-limited connectivity tests |
| Application | `IntegrationMappingService` | Declarative extraction-result → payload mapping |
| Infrastructure | Connector implementations | One adapter per connector type (SMB, SFTP, Graph, Google Drive, Azure Blob, S3, REST, webhook, SQL, data lake, analytics) |
| Infrastructure | `SecretStore` | Encrypt-at-rest secret persistence; environment-variable resolution |
| Infrastructure | `OutboundHttpClientFactory` | Named `HttpClient`s with per-destination timeout, retry and redacted logging |
| Api | `IntegrationsController` | Source, destination, catalog and health routes |
| Api | `IntegrationApiClientsController` | API client routes |
| Api | `IntegrationEnvironmentVariablesController` | Secret routes |
| Api | `IntegrationUploadLinksController` | Mobile upload link issuance and the public token-scoped upload route |

### 10.2 Changes to Existing Components

| Component | Change | Reason |
|---|---|---|
| `IDocumentStorageService` | Add a stream-based save overload; retain the `IFormFile` overload | Non-HTTP sources cannot supply an `IFormFile` |
| `BoldIdp.Domain.Documents.Document` | Add `SourceKind`, `SourceConnectorId`, `SourceExternalId`, `SourceLocation`, `SourceRetrievedAtUtc` | This is the **live** repository entity (`InMemoryDocumentRepository` stores `ConcurrentDictionary<Guid, Document>`); it currently records no source at all, so source lineage is unreadable on the read path |
| `DocumentContext` | Add the same source fields; keep `SourceSystem` as a compatibility projection | `DocumentContext` is the **legacy** aggregate used by the processing and review paths; it currently records source only as a free-text string |
| `IBackgroundJobQueue` | Introduce the typed envelope alongside the existing `Guid` contract | Connector jobs need type, tenant, payload and attempt count |
| `UploadDocumentForm` | Add optional `sourceConnectorId` and `files[]` | Batch upload and source attribution |
| `IntegrationPermissions` (new) | A dedicated permission class with its own claim type and `AddIntegrationPolicies()`, mirroring `SchemaPermissions` | Route-level authorization. **Not** an extension of `ReviewPermissions`, whose `All` set the placeholder handler grants wholesale |
| `PlaceholderAuthenticationHandler` | Resolve the integration permission claim; stop granting integration permissions by default | Without this, a route protected only by an integration permission cannot return `403` |
| `MappingDestination` | Extend for the new destination kinds | The existing enum already carries `SAP`, `Dynamics365`, `NetSuite`, `Oracle`, `Salesforce` and `Custom`; it is a configuration-name catalogue with no execution behind it |

### 10.3 Domain Layering Constraint

`tests/BoldIdp.ArchitectureTests/ArchitectureRulesTests.cs` asserts that `BoldIdp.Domain` does not reference assemblies whose names begin with `Syncfusion`, `Azure`, `Abbyy`, `Google`, `Amazon`, `BoldIdp.Infrastructure` or `BoldIdp.Application`. Every connector-specific type must therefore live in `BoldIdp.Infrastructure`, and the Domain must reference only connector-agnostic abstractions.

The ban is a **prefix** match on assembly names, so it does not currently cover the AWS SDK: `AWSSDK.*` assemblies do not begin with `Amazon`. The architecture test must be extended with `AWSSDK` before the Amazon S3 connector is landed, otherwise a vendor SDK could enter the Domain undetected.

---

## 11. Non-Functional Requirements

| ID | Category | Requirement | Target |
|---|---|---|---|
| NFR-01 | Performance | Source sync of 1,000 items completes within the configured window | ≤ 10 minutes |
| NFR-02 | Performance | Destination delivery of a single approved document | ≤ 5 seconds, p95 |
| NFR-03 | Performance | Integrations list endpoints | ≤ 500 ms, p95 |
| NFR-04 | Scalability | Concurrent connector jobs | ≥ 500 without queue starvation |
| NFR-05 | Availability | Integrations API availability | ≥ 99.5% (Phase 1 target) |
| NFR-06 | Security | Secrets encrypted at rest | AES-256 or platform-managed equivalent |
| NFR-07 | Security | Secrets never in logs, responses or source control | Zero exceptions |
| NFR-08 | Security | Tenant isolation on every connector query | Zero cross-tenant access |
| NFR-09 | Reliability | Source/destination job delivery | At-least-once with idempotent handling |
| NFR-10 | Observability | Correlation id propagation across HTTP, job and delivery | End-to-end traceable |
| NFR-11 | Maintainability | Adding a new connector type | No change to core pipeline or UI shell |
| NFR-12 | Compatibility | Existing routes and contracts unchanged | Zero breaking changes |

---

## 12. Acceptance Criteria

### 12.1 Framework

- [ ] A source connector can be registered, tested, enabled, synced and disabled through the API only.
- [ ] A destination connector can be registered, tested, enabled, delivered to and disabled through the API only.
- [ ] Every connector action produces an audit entry and updates the health record.
- [ ] A failed delivery retries with backoff, then enters a dead-letter state that can be replayed manually.
- [ ] Every read API returns secrets redacted — a masked fingerprint at most.
- [ ] Every connector query is tenant-scoped.

### 12.2 Inputs

- [ ] A browser upload still succeeds through the existing `POST /api/v1/documents/upload` contract.
- [ ] A multi-file browser upload registers every accepted file and reports a per-file outcome.
- [ ] A mobile upload link successfully ingests a document and rejects an expired, revoked or exhausted link.
- [ ] Each of the 11 source connector types has a passing integration test that ingests at least one document into the normal pipeline.
- [ ] Re-running a source sync does not create duplicate documents.
- [ ] Documents ingested from every source appear in the repository with correct source metadata and enter the shared lifecycle at `Registered` → `Queued`.

### 12.3 Outputs

- [ ] Each of the 5 destination connector types has a passing integration test that delivers one approved payload.
- [ ] A REST destination receives an `Idempotency-Key` and a correlation id.
- [ ] A webhook destination receives a verifiable HMAC signature and a stable event id.
- [ ] A database destination writes a tenant-scoped row with parameterised SQL and is idempotent on retry.
- [ ] A data-lake destination writes an atomically promoted object under the configured path template.
- [ ] An analytics destination writes a batch manifest enabling reconciliation.
- [ ] A document in `ReviewRequired` or `Failed` state is never delivered.

### 12.4 UI

- [ ] The `/integrations` route renders the four tabs and replaces the `UnderDevelopment` placeholder.
- [ ] The Sources tab lists all configured sources with status pills and supports test, sync, edit, enable/disable and delete.
- [ ] The Destinations tab lists all configured destinations with delivery counters and supports viewing and retrying delivery attempts.
- [ ] The API clients tab creates, lists, rotates and revokes clients, showing the secret exactly once.
- [ ] The Environment variables tab creates, lists, rotates and deletes variables, showing masked values only.
- [ ] The UI renders in both light and dark themes with no new hard-coded colours.

---

## 13. Risks and Dependencies

| ID | Risk / Dependency | Impact | Mitigation |
|---|---|---|---|
| RISK-01 | No durable persistence — all repositories are in-memory | Connector job state and delivery history are lost on restart | Persist integration state through EF Core before enabling connectors in production |
| RISK-02 | `IBackgroundJobQueue` carries only a `Guid` | Jobs cannot be routed by type or carry tenant/payload | Introduce the typed job envelope as the first implementation task |
| RISK-03 | Tenant resolution is a hard-coded default tenant pending SDK-015 | Cross-tenant leakage is possible once real tenants exist | Land the tenant-scoped model now; block production enablement until SDK-015 ships |
| RISK-04 | Authentication is a placeholder header handler | API clients cannot be validated | Ship real client-credentials token issuance in the API client work package |
| RISK-05 | `IDocumentStorageService` is `IFormFile`-coupled | Non-HTTP ingestion is blocked | Generalise the storage contract first (PIPE-04) |
| RISK-06 | No outbound HTTP client infrastructure | REST/webhook delivery has no transport | Add a named `HttpClient` factory with redaction as a foundation task |
| RISK-07 | SMB/SFTP require host-level connectivity and credentials | Deployment complexity | Validate connectivity in the target environment before committing the connector work packages |
| RISK-08 | Data-lake and analytics targets require platform-specific adapters | Scope growth | Implement a generic adapter contract first; add vendor adapters incrementally |
| RISK-09 | 11 sources × 5 destinations is a large surface | Delivery risk | Deliver the framework first, then vertical slices with independent acceptance gates |
| RISK-10 | Connector SDK packages introduce dependency vulnerabilities | Security posture | Run the dependency vulnerability gate per connector work package |

---

## 14. Rollout Plan

| Stage | Scope | Exit criterion |
|---|---|---|
| Stage 0 — Foundation | Job envelope, storage generalisation, outbound HTTP factory, secret store, permission set, integrations API skeleton | Framework unit and architecture tests pass |
| Stage 1 — First vertical slice | Web upload + batch upload + one destination (REST API) + API clients + environment variables + full Integrations UI | End-to-end browser upload → approval → REST delivery |
| Stage 2 — Storage sources | Shared folder, network drive, SFTP, Azure Blob, Amazon S3 | Each source passes its connector integration test |
| Stage 3 — Cloud platform sources | SharePoint, OneDrive, Google Drive | OAuth flows and incremental sync validated in a real tenant |
| Stage 4 — Remaining destinations | Webhooks, databases, data lakes, analytics platforms | Each destination passes its connector integration test |
| Stage 5 — Hardening | Load, chaos, security review, connector health dashboard, reconciliation reporting | NFR targets met and security audit passed |

---

## 15. Open Decisions

| ID | Decision | Recommendation | Owner |
|---|---|---|---|
| DEC-01 | Persistence technology for integration state | EF Core with PostgreSQL — the recommendation aligns with the intent recorded in `openspec/architecture/Server-Solution-Architecture.md` §6.4 ("future PostgreSQL for persistence"), but no architecture document currently names a persistence technology and the codebase has no EF Core today | Architecture |
| DEC-02 | Background job transport for production | Durable queue (Azure Service Bus or RabbitMQ) behind the typed job envelope | Architecture |
| DEC-03 | Secret encryption key custody | Platform-managed key with envelope encryption; Key Vault as an option | Security |
| DEC-04 | Mobile upload link flow | Single-use links with a short TTL, bound to one tenant | Product / Security |
| DEC-05 | Analytics platform scope in Stage 4 | One generic warehouse adapter contract first; vendor adapters later | Product |
| DEC-06 | Whether shared folder and network drive are one connector or two | Two connector IDs over one SMB implementation — the configuration surface differs | Architecture |
| DEC-07 | Malware scanning provider for connector-ingested files | Same provider as the web upload path — one scanning policy for all sources | Security |
| DEC-08 | Webhook payload versioning | `X-BoldIdp-Event` version segment, consumers pin a version | Architecture |

---

## 16. Traceability Matrix

> **Scope note.** The Phase-1 Harness §5.9 lists a narrower set of supported targets (SAP, Dynamics 365, Salesforce, SharePoint, REST APIs, database targets) than the 16 connectors specified here. This requirement deliberately extends the harness target list; the harness document should be reconciled with this specification before the connectors are implemented.

| Requirement | Source | Verification |
|---|---|---|
| SRC-C01…C10 | HLR 3.1, Phase-1 Harness 5.1, 6.1 | Connector contract unit tests |
| SRC-W01…W06 | Existing upload contract, Phase-1 Harness 5.1 | Upload integration tests |
| SRC-SP/OD/GD | Phase-1 Harness 5.1 (SharePoint), Phase-1 Core IDP §3 | Connector integration tests |
| SRC-SF, SRC-ND, SRC-FT, SRC-AB, SRC-S3 | User request (storage sources) | Connector integration tests |
| DST-C01…C12 | HLR 3.10, Phase-1 Harness 5.9, 6.5 | Delivery contract unit tests |
| DST-R/W/D/L/A | User request (output methods), Phase-1 Harness 5.9 | Connector integration tests |
| CFG-01…08 | BRD §7, AGENTS.md directive 9 | Secret-handling tests and code review |
| TEN-01…06 | BRD §7, AGENTS.md server rules | Tenant-isolation tests, architecture tests |
| REL-01…10 | Phase-1 Harness 6.5, HLR 3.10 | Retry/dead-letter/health tests |
| PIPE-01…06 | HLR 3.3 (lifecycle), Phase-1 Harness 5.2 | Existing suite must remain green |
| NFR-01…12 | Phase-1 Harness §7 | Performance and security gates |
| UI-01…10 | `bold-idp` repo → `openspec/uiux/UI-Standards.md` and `Screen-Catalog.md` (SCR-013) | Client component tests and visual review |

---

## 15. ✅ Architecture Decisions Resolved

Three critical runtime decisions were needed to finalize implementation and network configuration. These have been **confirmed and documented** below.

### 15.1 ✅ Runtime Platform: Docker Container

**Decision:** Bold IDP Server will be deployed as a **Docker container image** (e.g., via Docker Compose, Kubernetes on AKS, or ECS).

**Implications for connectors:**

1. **Container networking:**
   - Service runs inside a container; network traffic uses the host's NAT or container gateway
   - Egress IP / NAT range will be provided by infrastructure team for firewall rules

2. **Shared Folder and Network Drive sources:**
   - SMB shares must be mounted as Docker volumes or Kubernetes PersistentVolumes (via CSI drivers)
   - On **Kubernetes:** use `csi-driver-smb` to mount SMB shares as PVs
   - On **Docker Compose:** bind-mount the UNC path or use SMB plugin
   - Requires node-level SMB driver installation and share mounting

3. **Service identity:**
   - On **Windows hosts:** use Windows Managed Group Service Account (GMSA) for Kerberos authentication to SMB
   - On **Linux hosts:** use Kerberos credentials or SMB username/password passed via secrets
   - Identity is used to authenticate to SMB shares and SFTP hosts

4. **Volume persistence:**
   - Sync and delivery job state will be persisted via Docker volumes or Kubernetes PVs
   - Log aggregation will be configured via container logging drivers or sidecar agents

**Reference requirements:** SRC-OPS-02, SRC-OPS-06, SRC-SMB01

### 15.2 ✅ Cloud Connectivity: Public HTTPS Egress (No Private Endpoints)

**Decision:** Azure Blob Storage and Amazon S3 will be accessed over the **public internet using standard HTTPS (TCP 443)**. **No private endpoints, VPC peering, or ExpressRoute required.**

**Implications for connectors:**

1. **Azure Blob Storage:**
   - Standard public endpoint: `https://<account>.blob.core.windows.net`
   - Authentication: **Managed Identity** (preferred) or Storage Account Key
   - Network: outbound HTTPS / TCP 443 to `*.blob.core.windows.net`
   - No VNet peering, private endpoints, or ExpressRoute

2. **Amazon S3:**
   - Standard public endpoint: `https://s3.<region>.amazonaws.com`
   - Authentication: **IAM Role** (preferred) or Access Key / Secret Access Key
   - Network: outbound HTTPS / TCP 443 to `s3.<region>.amazonaws.com`
   - No VPC endpoint, VPN, or ExpressRoute

3. **SaaS platforms (SharePoint, OneDrive, Google Drive):**
   - Continue with existing public-internet architecture (Microsoft Graph, Google Drive API)
   - No changes required; same outbound HTTPS / TCP 443 to vendor endpoints

4. **Network configuration:**
   - Infrastructure team will add outbound firewall rules for the Bold IDP container egress IP / NAT range to the endpoints above
   - No inbound rules required; all connectors are outbound-initiated

**Benefit:** Significantly simplifies network design, reduces infrastructure cost, and allows connector implementation to proceed without waiting for private endpoint provisioning.

**Reference requirements:** SRC-S3-01, SRC-AZURE-01, SRC-OPS-03

### 15.3 ✅ Service Identity: Extend Existing Bold IDP Runtime Identity

**Decision:** Bold IDP already has a **runtime service identity**. All connectors will **extend and reuse** this identity rather than create a new least-privilege role. This identity will be granted permissions on each source and destination as needed.

**Implications for connectors:**

1. **On-premises file access (SMB / SFTP):**
   - Existing runtime identity will be added to the SMB share ACL and SFTP authorized_keys
   - Network / infrastructure team will perform the provisioning
   - No new service account will be created

2. **Azure Blob Storage:**
   - Existing Bold IDP managed identity will be assigned the **Storage Blob Data Reader** role
   - Scoped to the specific storage account and container
   - Azure portal or CLI: role assignment on the IAM service principal

3. **Amazon S3:**
   - Existing Bold IDP IAM role will be assigned an **S3 read policy**
   - Policy scoped to the specific bucket and prefix (least-privilege)
   - IAM policy: read-only on `arn:aws:s3:::bucket/prefix`

4. **SaaS platforms (Entra, Google, Salesforce):**
   - Existing registered apps and service principals will be reused where they exist
   - New app registrations created only if none exist for a platform
   - OAuth consent flow uses existing registered app credentials

5. **Benefits:**
   - Reduces identity sprawl and complexity
   - Simplifies auditing (fewer principals to track)
   - Leverages existing IAM governance
   - Avoids duplicate provisioning processes

**Owner actions:**
- **Infrastructure/Identity team:** confirm the existing Bold IDP runtime identity name, type (Windows GMSA, Kubernetes service account, IAM role, managed identity), and provisioning mechanism
- **Connector implementation:** document which platforms require identity extension (permitting, policy assignment, app consent)

**Reference requirements:** SRC-OPS-01, SRC-SEC-01, REQ-SEC-02, REQ-SEC-03

---

## 16. Deployment Readiness Checklist

✅ **Resolved decisions:**
- Runtime platform: **Docker container** (Kubernetes, Docker Compose, or ECS)
- Cloud connectivity: **Public HTTPS** (no private endpoints)
- Service identity: **Reuse existing** (no new role)

⏳ **Remaining infrastructure actions** (for network/IAM teams):
- [ ] Provide Bold IDP container egress IP / NAT range for firewall rules
- [ ] Grant outbound firewall rules (TCP 443 to Azure / S3 endpoints, TCP 445 to SMB hosts, TCP 22 to SFTP hosts)
- [ ] Confirm existing Bold IDP runtime identity name and provisioning method
- [ ] Add SMB volume mount configuration (CSI driver for Kubernetes, bind mount for Docker)
- [ ] Create or mount test storage locations for connector validation
- [ ] Document per-connector access provisioning procedure for operators

---

## 17. Appendix A — Connector Catalog Summary

| Connector ID | Category | Kind | Direction | Credential types |
|---|---|---|---|---|
| `web-upload` | User source | Browser upload | Push | Session / API client |
| `batch-upload` | User source | Multi-file upload | Push | Session / API client |
| `mobile-upload` | User source | Issued link / token | Push | Scoped upload token |
| `sharepoint` | Storage source | SharePoint site / drive | Pull | OAuth 2.0 (app or delegated) |
| `onedrive` | Storage source | OneDrive drive | Pull | OAuth 2.0 (app or delegated) |
| `google-drive` | Storage source | Google Drive folder | Pull | OAuth 2.0 (service account or auth code) |
| `shared-folder` | Storage source | UNC shared folder | Pull | Service identity / domain credential |
| `network-drive` | Storage source | SMB network drive | Pull | Service identity / domain credential |
| `sftp` | Storage source | SFTP server | Pull | SSH key / password |
| `azure-blob` | Storage source | Azure blob container | Pull | Managed identity / service principal |
| `amazon-s3` | Storage source | S3 bucket | Pull | IAM role / access key |
| `rest-api` | Destination | HTTP endpoint | Push (delivery) | None / Bearer / Basic / API key |
| `webhook` | Destination | Signed HTTP callback | Push (delivery) | HMAC signing secret |
| `sql-database` | Destination | SQL Server / PostgreSQL | Push (delivery) | Connection string secret |
| `data-lake` | Destination | S3 / ADLS object store | Push (delivery) | Cloud identity / access key |
| `analytics-platform` | Destination | Warehouse / analytics ingest | Push (delivery) | Platform credential secret |

**Total:** 11 input methods (3 user + 8 storage), 5 output methods, 16 connector types.

---

## 18. Appendix B — Glossary

| Term | Definition |
|---|---|
| Connector | A configurable adapter that moves documents into or results out of Bold IDP |
| Source connector | An inbound connector; pulls or receives documents |
| Destination connector | An outbound connector; delivers approved results |
| Connection | A tenant-scoped, named configuration instance of a connector type |
| Sync run | One execution of a pull against a storage source |
| Delivery attempt | One execution of a push against a destination |
| Dead letter | A delivery that exhausted its retry budget and requires manual replay |
| Environment variable | A named, encrypted, write-only secret referenced by connectors |
| Idempotency key | A deterministic value that prevents duplicate side effects on retry |
| Mapping | A declarative rule set that projects an extraction result onto a destination payload |
