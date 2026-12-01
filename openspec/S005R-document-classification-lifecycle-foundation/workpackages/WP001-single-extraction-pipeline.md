# WP001 Single Extraction Pipeline & Classification Integration

| Field | Value |
|---|---|
| Work Package ID | WP001 |
| Name | Single Extraction Pipeline & Classification Integration |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001A, WP001B |
| Spec references | FR-4, FR-4A, FR-4B, §3.2, FR-10 (partial). Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Classification today is extension-based and runs before extraction. The processor must call `ExtractDataAsJson()` exactly once, normalise the result, run the Classification Engine on it, and reuse the same result downstream.

## Scope
- Reorder `BackgroundDocumentProcessor`: Processing -> OCR -> extraction once (normalised, WP001A) -> Classification Engine (WP001B) -> Schema Resolution (WP003/WP004) -> persist -> review decision.
- Replace the extension-based `BuildClassificationResult` call with the Classification Engine; keep `ClassificationResult` as the detail record.
- Hold the Normalized Extraction Result in the processing context and reuse it for classification, resolution and future consumers; no second extraction call (including retries inside the same run).
- Stop overwriting `SourceDocumentType` with the content type (processor ~l.147); the hint is input metadata only.
- Classification failure: Unknown, confidence 0, `ClassificationFailed` history; hard extraction exception -> Failed.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs (IExtractionProvider)
- src/BoldIdp.Infrastructure/Infrastructure.cs
- src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs
- tests/BoldIdp.UnitTests/BackgroundDocumentProcessorTests.cs
- tests/BoldIdp.ArchitectureTests/ArchitectureRulesTests.cs

## Architecture Requirements
- Reuse: extend the existing processor and extraction provider seam; no ClassificationService or V2. Domain stays free of Application references. Engine and provider are not referenced from Api query paths (architecture test).
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- `ExtractDataAsJson()` is called exactly once per processing run (call-count test with a spy provider); the same normalised result feeds classification and resolution.
- Invoice content -> `Invoice`; PO content -> `Purchase Order`; garbage -> `Unknown`, regardless of file name or hint.
- Engine invoked exactly once per run; never from query handlers or controllers (architecture test).
- Upload hint preserved on `SourceDocumentType`.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R1, R4, R7, R13 (see `../risk-assessment.md`)
- Implementation: pipeline reorder changes audit order (ClassificationStarted now after extraction); WP006 and the consistency validator must be updated together.

## R2 Schema Package Impact
- The processor consumes the engine (WP001B) and resolver (WP003) only; it never reads package assets directly and never invokes the package factory or validator.
- Pipeline order unchanged: extract once -> normalise -> classify -> resolve -> persist (SchemaPackage is a configuration lookup behind resolution, not a pipeline stage that executes).

## Rollback Strategy
Revert commit; behaviour returns to the previous pipeline order and extension-based placeholder. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
