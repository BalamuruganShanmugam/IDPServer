# Exports, Destinations and Environment Variables

Spec format: leaf-v3
Specification ID: SV-EXPORT
Domain: integrations
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

From a completed document to a delivery. Clients: S-009B and C-DESTINATIONS in bold-idp. Background: `openspec/specs/integration/S-009A-*` and `openspec/specs/integrations/S-011-Destinations-and-Environment-Variables-Spec.md`.

Code: `src/BoldIdp.Application/Exports/`, `src/BoldIdp.Application/Integrations/`, `src/BoldIdp.Infrastructure/Integrations/`, `ExportsController`, `IntegrationDestinationsController`, `EnvironmentVariablesController`.

## 1. Creating jobs

`CreateExportJobHandler` reacts to `ReviewCompleted` and to automatic approval.

- One job per saved destination and document; an existing job is never duplicated. So approving a document again after a reprocess sends nothing to a destination that already has a job for it.
- Paused destinations get a waiting job after a review, but none after automatic approval (SG-19).
- With no destination saved, the package's own API mapping is used; without one no job is created and the document is `NotExported`. Having no destination is not a failure.
- `POST /documents/{id}/export` (`Review.Manage`) exports an approved document to every saved destination that does not have it yet, for example one approved before the first destination was saved. 202 with `exportId` and `status`; 404 unknown document; 409 `NothingToExport` when it is not approved, there is nothing new to export, or the export failed.
- The payload is a snapshot of the approved values shaped like the schema: every field present, empty values null, tables as arrays. Values outside the schema are left out.
- `blockExportOnValidationFailure` stops the export when an Error rule still fails and the approval was not an override.

Failure reasons before delivery: `ConfigurationInvalid`, `MappingValidationFailure`, `PayloadGenerationFailure`, `ValidationFailed`.

## 2. Delivery

`ExportScheduler` runs every 30 s (`ExportScheduler:PollIntervalSeconds`).

`Pending -> Queued -> Exporting -> Exported`, or `Failed` and back to Queued, or `FailedPermanent` after 3 attempts. There is no waiting time between attempts beyond the scheduler interval. A job stuck in Exporting for 15 minutes is recovered. A paused destination uses no attempt.

Manual retry (`POST /exports/{id}/retry`, `Review.Manage`) works only on FailedPermanent, else 409. Each retry gives one attempt. A job without payload is built again from the approved review.

`/exports/monitoring`: Offline after three failures in a row, Warning on any failure in the last five.

## 3. Destinations

Types that deliver: `RESTWebhook`, `SqlDatabase`, `SFTP`. The other enum values have no dispatcher.

| On save | Effect |
|---|---|
| REST | the endpoint must be reachable, else 400 |
| SFTP | the folder must exist, or is created when `createFolderIfMissing` is on |
| Database | requested table changes are applied; two destinations may not write the same table (409) |
| any | unique name (409); `version` must match, a stale one answers 500 today (SG-22) |

- REST: POST only; Bearer, API key, Basic, OAuth client credentials; the job id is the idempotency key.
- SFTP: uploads to `.tmp`, then renames, or writes directly when the server forbids it.
- Database: a table created by Bold IDP carries a marker and is "managed": columns may be added and a new export replaces the document's rows. Any other table is never altered. Unreadable values are left empty and listed. A delivery is one transaction. "Send sample" is rolled back.
- `DestinationSchemaReconciler` keeps mappings in step with the schema (SV-SCHEMA section 3).

Field mapping, formats and table rules must match the client's preview code; see C-DESTINATIONS.

## 4. Access

| Call | Needs |
|---|---|
| list, read, preview documents, supported types, inbox | `Integrations.Read` |
| list environment variables | `Integrations.Read` |
| create, update, delete, test, sample, database calls | `Integrations.Manage` |
| exports | `Review.Read` in the document's schema |

Reading a destination returns `configurationJson` with every typed secret blanked, and `savedSecrets` names the blanked ones. A blank secret sent back keeps the saved one, unless the address or user name changed (`SavedSecrets`, `IntegrationSecretExposureApiTests`).

`GET /preview-documents` looks for approved reviews under the integrations tenant, where none exist, so the client always falls back to sample data (SG-02).

`POST /{id}/deliver` answers `NotImplemented` except for the local test inbox.

## 5. Environment variables

`EnvironmentVariableService`: name `^[A-Z][A-Z0-9_]*$`, value encrypted with AES-256-GCM (`Integrations:SecretEncryptionKey`), never returned. `env:NAME` is resolved when used.

Delete is refused (409) while a destination refers to the variable. References in email, SFTP and AI settings are not checked (SG-21).

If the encryption key changes, all stored secrets must be entered again.

## Acceptance Criteria

- AC-1 A document is delivered at most once per destination without a manual retry.
- AC-2 A table Bold IDP does not manage is never altered.
- AC-3 The delivered payload is the stored snapshot.

Tests: `tests/BoldIdp.UnitTests/Exports/`, `DestinationDeliveryTests`, `DatabaseDestinationDispatcherTests`, `EnvironmentVariable*Tests`; `ExportRetryApiTests` in `tests/BoldIdp.IntegrationTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-30 | EXPORT-NO-DESTINATION | not assigned | bugfix | An approved document is no longer recorded as a failed export when no destination is set up; new `POST /documents/{id}/export` sends it later. Failed exports recorded before this change stay and can still be retried. Test suites NOT RUN | 1 |
| 2026-12-31 | T-007 | not assigned | docs | Corrected from the code: reading destinations needs `Integrations.Read` and typed secrets are never returned (SG-20 was already fixed). No code change | 4 |
