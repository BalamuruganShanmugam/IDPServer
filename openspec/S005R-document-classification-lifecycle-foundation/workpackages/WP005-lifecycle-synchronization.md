# WP005 Lifecycle Synchronization

| Field | Value |
|---|---|
| Work Package ID | WP005 |
| Name | Lifecycle Synchronization |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP002, WP004 |
| Spec references | FR-1, FR-2, FR-3, FR-8, FR-9. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Status is written from ~12 places with no guard; lifecycle must be canonical, guarded, include Archived and enforce metadata-before-visibility.

## Scope
- Add `DocumentStatus.Archived = 6`; update label switches, `MatchesStatus` filter, KPI summary (Archived count) in MappingProfiles/Documents.
- Add one guarded transition method on `DocumentContext` implementing the spec table; invalid move throws a domain exception.
- Guard: entering Ready, ReviewRequired or Completed requires non-empty DocumentType, ClassificationConfidence, SchemaName and SchemaVersion.
- Migrate every direct writer: processor (Ready, ReviewRequired, Failed, Processing), `Documents.cs` (Processing x2, Completed, ReviewRequired x2), `ReviewRecordService` reconciliation. Constructor Uploaded stays.
- Archived is read-only: reject reprocess/override/review commands.
- Do not add new CurrentStage consumers; keep review state out of Status.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs
- src/BoldIdp.Application/Documents.cs
- src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs
- src/BoldIdp.Application/Reviews/Creation/ReviewRecordService.cs
- src/BoldIdp.Application/MappingProfiles.cs
- tests (transition matrix, lifecycle sync)

## Architecture Requirements
- Reuse: One guarded transition method on `DocumentContext`; no LifecycleManager. CQRS: commands change state, queries read `Document.Status` only. Review state never written into Status.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- All 7x7 status pairs asserted against the spec table.
- Ready/ReviewRequired/Completed without classification or schema metadata fails the document (WorkflowFailed).
- Review state change never alters Document.Status.
- KPIs, filters, grid agree incl. Archived; stage set to InReview changes nothing.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R2, R3, R12 (see ../risk-assessment.md) (see `../risk-assessment.md`)
- Implementation: highest regression surface (12 writers). Data: documents in states that violate the new table are logged, not coerced.

## R2 Schema Package Impact
- Metadata guard unchanged (type, confidence, schema name, version). Package configuration is not a lifecycle input; a missing or disabled package resolves to the fallback package and never blocks a transition.

## Rollback Strategy
Revert per-writer commits; Archived enum value harmless. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
