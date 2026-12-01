# WP001B Classification Engine Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001B |
| Name | Classification Engine Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001A, WP001E, WP001K (R2) |
| Spec references | FR-4, FR-4A, FR-4C, §3.3. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R1. |

## Business Objective
Classification must be application-owned, content-based and replaceable; this package delivers the engine contract, the first rule-based implementation and the Classification Result extensions.

## Scope
- Add `IClassificationEngine` (Application contract) consuming `NormalizedExtractionResult` and returning `ClassificationResult`; rule-based implementation over fields, tables, entities, metadata and keyword signals.
- Extend the existing `ClassificationResult` with `ClassificationConfidence`, `MatchedSchema`, `ClassificationTimestamp`, `ClassificationSource`; keep the candidate list (seam for top-N).
- Platform vocabulary normaliser (Invoice, Purchase Order, Bank Statement, Receipt, Tax Document, ID Card, Passport, Unknown); unrecognised -> Unknown; confidence below `Processing:Classification:MinConfidence` (default 0.5, D6) -> Unknown.
- Engine ignores file name, extension, MIME type and upload hints (tests with misleading inputs).
- Remove extension-based `BuildClassificationResult` logic (wired in WP001).

## Out Of Scope
Schema Registry, validation engine, dynamic forms, workflow routing engine, analytics engine, schema publishing, schema designer, AI classification, persisting the Normalized Extraction Result, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs (ClassificationResult)
- src/BoldIdp.Application/Processing/ (engine contract, rule engine, normaliser)
- tests/BoldIdp.UnitTests/ (engine rule tests)
- tests/BoldIdp.ArchitectureTests/ArchitectureRulesTests.cs

## Architecture Requirements
- Reuse: extend `ClassificationResult`; no `ClassificationService`, no V2. Future AI Classification Engine implements the same contract. Engine is not injected into query handlers or controllers (architecture test).
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Invoice, PO, bank statement, receipt, tax, ID card and passport content classify correctly with confidence in 0.0-1.0; garbage -> Unknown.
- Identical input gives identical output (deterministic).
- File name / extension / MIME / hint changes do not alter the result.
- Result carries type, confidence, matched schema name, timestamp, source.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.


## Risks
R1, R7, R13, R15 (see ../risk-assessment.md)

## R2 Schema Package Impact
- Rule source: the engine reads keywords, regex patterns and thresholds from `ClassifierDefinition` via `ISchemaPackageSource` (WP001K, WP001E); it holds no private rule copy.
- Effective threshold = `max(package threshold, Processing:Classification:MinConfidence)` (D7).
- Weak generic keywords (`tax`, `tin`, `return`, `total`, `account`, `statement`) must not decide a type alone; add calibration tests.
- LLM escalation settings are read as contract data only; never invoked.
- Dependencies now: WP001A, WP001E, WP001K.

## Rollback Strategy
Revert; engine unused until WP001 wires it.
