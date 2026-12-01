# WP008 Review Queue API Exposure

| Field | Value |
|---|---|
| Work Package ID | WP008 |
| Name | Review Queue API Exposure |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP002, WP004 |
| Spec references | FR-12 (review), FR-8.3. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
The Review Queue has no type/schema columns; reviewers need persisted metadata without per-row document lookups.

## Scope
- Add `SchemaName` and `SchemaVersion` (snapshot) to `Review`, set in `Review.Create` from the persisted document via `ReviewRecordService.ToEvent` / `ExtractionCompletedEvent` (additive field); `DocumentType` already on `Review`.
- Add `DocumentType`, `SchemaName` and `SchemaVersion` to `ReviewQueueItemDto` and `SchemaName`/`SchemaVersion` to `ReviewWorkspaceReviewDto` and `DocumentReviewDto`.
- `ToEvent` reads persisted `DocumentContext` metadata (not `ClassificationResult`); the review snapshot is the future input for the Review Policy Engine contract; and fails fast if empty for reviewable documents.
- Override handler updates the review snapshot.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Reviews/Review.cs
- src/BoldIdp.Application/Reviews/Creation/*
- src/BoldIdp.Application/Reviews/Queue/ReviewQueue.cs
- src/BoldIdp.Application/Reviews/Workspace/ReviewWorkspace.cs
- src/BoldIdp.Contracts/Contracts.cs
- review API tests

## Architecture Requirements
- Reuse: Snapshot on existing `Review` aggregate at creation; enhance existing queue/workspace DTOs; keep the 'no repository data in queue' rule by using the snapshot, not a document join.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Queue and workspace JSON contain both fields.
- Reviews created before this change return null schema until backfill (WP010 covers reviews).
- No new review endpoint.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R5, R6 (see ../risk-assessment.md) (see `../risk-assessment.md`)
- Data: reviews created before WP008 have no snapshot; WP010 backfills them.

## R2 Schema Package Impact
- No package data in review DTOs; only persisted schema metadata.

## Rollback Strategy
Revert; additive. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
