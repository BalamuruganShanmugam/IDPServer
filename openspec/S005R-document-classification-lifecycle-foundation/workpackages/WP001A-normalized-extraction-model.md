# WP001A Normalized Extraction Model

| Field | Value |
|---|---|
| Work Package ID | WP001A |
| Name | Normalized Extraction Model |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | None |
| Spec references | FR-4B, §3.2. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R1. |

## Business Objective
Give the platform a provider-independent extraction contract so classification, validation, review, routing and analytics never depend on Syncfusion types.

## Scope
- Add `NormalizedExtractionResult` (`Text`, `Fields`, `Tables`, `Entities`, `Metadata`) and its element types in Domain; no vendor types, no Application references.
- Map `SyncfusionDocumentExtractionProvider` / `ExtractDataAsJson` output into the model inside the Infrastructure adapter; the adapter is the only place that sees raw JSON.
- Extend the existing `IExtractionProvider` result path (no new provider abstraction, no V2).
- Mapper unit tests with representative invoice, PO, bank statement, receipt, tax, ID and passport JSON samples; unknown/missing sections map to empty collections.

## Out Of Scope
Schema Registry, validation engine, dynamic forms, workflow routing engine, analytics engine, schema publishing, schema designer, AI classification, persisting the Normalized Extraction Result, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs (or a sibling Domain file for the model)
- src/BoldIdp.Infrastructure/Infrastructure.cs (Syncfusion adapter mapping)
- tests/BoldIdp.UnitTests (mapper tests)
- tests/BoldIdp.ArchitectureTests (Domain has no vendor references)

## Architecture Requirements
- Reuse: extend the existing provider seam; the model is a pipeline value, not persisted. Provider replacement (Azure AI Document Intelligence, ABBYY) only requires a new adapter.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Model exists with the five canonical members and no vendor type references (architecture test).
- Syncfusion adapter output maps losslessly for fields, tables and entities used by classification rules.
- Empty or malformed provider output yields an empty model, not an exception.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.


## Risks
R1, R13, R14 (see ../risk-assessment.md)

## R2 Schema Package Impact
- No change. Package contracts do not depend on the Normalized Extraction Result; test definitions reference field names only.

## Rollback Strategy
Revert; model unused until WP001B/WP001 consume it.
