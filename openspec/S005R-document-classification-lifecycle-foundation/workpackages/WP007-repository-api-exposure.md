# WP007 Repository API Exposure

| Field | Value |
|---|---|
| Work Package ID | WP007 |
| Name | Repository API Exposure |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP002, WP004 |
| Spec references | FR-12 (repository), FR-8.2. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Repository clients show placeholder type/schema; the API must return persisted values through the existing DTOs.

## Scope
- Inbox, repository, detail, summary and investigation DTOs: `documentType`, `classificationConfidence`, `schemaName`, `schemaVersion` from persisted fields; `Schema` kept as alias.
- Non-terminal documents with no metadata return null, not empty string/placeholder.
- Status filter accepts Archived; Processing = Processing + Uploaded.
- Verify `RepositoryContracts.cs` DTOs and add missing properties; XML docs on all new members; Swagger additive only.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Contracts/Contracts.cs
- src/BoldIdp.Contracts/RepositoryContracts.cs
- src/BoldIdp.Application/MappingProfiles.cs
- src/BoldIdp.Application/RepositoryInvestigation.cs
- integration tests

## Architecture Requirements
- Reuse: Enhance existing DTOs and `MappingProfiles`; additive JSON only; no new endpoints, no V2.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Repository response JSON contains persisted values.
- No call to classifier/resolver in repository handlers (architecture test).
- Existing clients still bind (alias retained).

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R4 (see ../risk-assessment.md) (see `../risk-assessment.md`)


## R2 Schema Package Impact
- No package endpoints or DTOs are added; package API is reserved (FR-7N).

## Rollback Strategy
Revert; additive DTO fields. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
