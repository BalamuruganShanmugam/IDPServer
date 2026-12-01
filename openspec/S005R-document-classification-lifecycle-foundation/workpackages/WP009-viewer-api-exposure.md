# WP009 Viewer API Exposure

| Field | Value |
|---|---|
| Work Package ID | WP009 |
| Name | Viewer API Exposure |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P1 |
| Dependencies | WP002, WP004 |
| Spec references | FR-12 (viewer). Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
The Viewer must display persisted metadata and never trigger classification.

## Scope
- Add `SchemaName`, `SchemaVersion` and `ClassificationConfidence` to `DocumentViewerMetadataDto`, `DocumentSummaryDto`/`ClassificationSummaryDto` as appropriate; `DocumentType` reads persisted field.
- Viewer open path must not call the Classification Engine, Schema Resolver or extraction provider.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Contracts/Contracts.cs
- src/BoldIdp.Application/MappingProfiles.cs
- viewer tests

## Architecture Requirements
- Reuse: Enhance existing viewer DTOs; viewer query handlers must not call the classifier.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Viewer open returns persisted metadata.
- Test with a spy classifier proves zero calls on open.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
low (see ../risk-assessment.md) (see `../risk-assessment.md`)


## R2 Schema Package Impact
- No package data in viewer DTOs.

## Rollback Strategy
Revert; additive. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
