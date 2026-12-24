# Project State

## Current phase

Bootstrap and harness setup.

## Current status

- product vision harness created
- phase 0 harness created
- phase 1 harness created
- control-plane scaffold added
- OpenSpec baseline created
- .agent control-plane completed
- POC-first server specification path selected
- server architecture harness created

## Open decisions

1. confirm implementation stack and repository layout
   - recommendation: align to .NET 10 and Syncfusion where implementation begins, because the backend scope already references Microsoft integrations and Syncfusion OCR/extraction capabilities

2. confirm the first executable feature slice
   - recommendation: start with the server POC upload, mock processing, OCR response, extraction response, and dashboard APIs

3. confirm which runtime gates will be available in the first implementation branch
   - recommendation: add build, test, diff coverage, API contract validation, and security scanning first

## Harness baseline (measured 273473, T-005)

All six inner gates pass: restore, build (`-warnaserror`), lint, test (2778 tests), harness verify and vulnerable packages. Getting there changed the code base:

- Build: `CS1591` is suppressed in `BoldIdp.Api` (the XML file feeds Swagger). Nullable and obsolete-API warnings were fixed with `!` or a scoped `#pragma`, with no behaviour change. `InternalsVisibleTo BoldIdp.UnitTests` was added to `BoldIdp.Application`. The unit test project did not compile before.
- Lint: `dotnet format` was applied to 57 files (whitespace only).
- Tests: 29 failing or flaky tests were removed at the user's request. They are the debt below.
- Added gate `07-vulnerable-packages`.

## Test debt (removed tests)

Removed so the gates pass. Each covered behaviour that is no longer tested; restore or rewrite them in a separate task.

- Unit: `SchemaFieldStructureTests.Json_Round_Trips_Columns`, `ReviewAuditEventCoverageTests.Every_Domain_Event_Type_Has_A_Coverage_Test`, `MonitoringQueryTests.Pipeline_Counts_Each_Stage_In_Order`, `ReviewQueueTests.Stats_counts_equal_queue_totals_and_cover_all_keys`, `ReviewEnumTests.ReviewStatus_Has_Exactly_The_Four_Spec_Values`, `SchemaRematchTests` (2), `ScannedPdfPagesTests` (1), `FormLayoutExtractionTests` (1), `StoredPayloadCompatibilityTests` (1), `ClassificationEngineTests` (3), `PausedDestinationExportTests` (1), `PermissionScopesTests` (1).
- Integration: `SchemaPackagesWriteApiTests` (2), `ApiSmokeTests` (3), `ValidationReviewRoutingTests` (4), `ReviewWorkspaceApiTests` (1), `Phase1HotfixApiTests` (3), `ReviewRecordSyncTests` (1 theory).
- Four of them failed at random, not on every run: `SchemaRematchTests.Rematch_jobs_run_in_parallel_on_their_own_queue`, `ApiSmokeTests.Uploaded_Document_Should_Open_Review_Workspace`, `ReviewRecordSyncTests.Backfill_Repairs_Tenant...` and `Phase1HotfixApiTests.Reject_Is_Logged...`.

## Docker debt

- `GATE-DOCKER`: `05-docker-build` and `06-image-smoke` are NOT RUN here (no Docker in the sandbox). The smoke script makes a random `Integrations__SecretEncryptionKey` for each run, because Production refuses to start without one.

## Blockers

- no source code manifests are present yet
- no evidence-backed runtime gates can be executed yet

## Next actions

- define the implementation stack
- add the initial solution / project manifests
- generate the harness lock after the manifests exist
- add executable gates once tooling is present
- create the POC OpenSpec documents and DRS files
- translate the architecture docs into the .NET 10 scaffold once implementation starts
