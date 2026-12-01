# WP004 Schema Metadata Persistence

| Field | Value |
|---|---|
| Work Package ID | WP004 |
| Name | Schema Metadata Persistence |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP002, WP003 |
| Spec references | FR-7, FR-7A. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Schema name is computed from the upload hint at read time; it must be persisted and authoritative.

## Scope
- Add `SchemaName` (string?, max 128), `SchemaVersion` (string?, max 32, default `1.0`) and `SchemaSource` (string?, default `System`) to `DocumentContext`.
- Processor calls the Schema Resolver once after classification and stores the Schema Metadata; override handler re-resolves.
- `DocumentMappingProfile`: `SchemaName`, `SchemaVersion` and `Schema` (alias) read the persisted fields; remove `SourceDocumentType`-based computation.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs
- src/BoldIdp.Application/MappingProfiles.cs
- src/BoldIdp.Application/Documents.cs
- src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs

## Architecture Requirements
- Reuse: Field on existing `DocumentContext`; DTO properties already exist or are added to existing records.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Invoice content -> persisted `Invoice Processing` / `1.0`; PO content -> `Purchase Orders` / `1.0`.
- `Schema` equals `SchemaName` in the inbox DTO.
- Resolver called once per run (call-count).

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R4, R5 (see ../risk-assessment.md) (see `../risk-assessment.md`)
- Data: same legacy-gap as WP002. Migration: none (in-memory); logical column per spec §9.

## R2 Schema Package Impact
- `SchemaName`, `SchemaVersion`, `SchemaSource` come from the resolved package projection. `PackageId` and `PackageVersion` are not persisted on the document in S005R (D8); a future registry spec may add them additively.

## Rollback Strategy
Revert; field additive. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
