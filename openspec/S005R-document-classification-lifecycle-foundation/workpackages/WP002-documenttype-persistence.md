# WP002 DocumentType & Classification Confidence Persistence

| Field | Value |
|---|---|
| Work Package ID | WP002 |
| Name | DocumentType & Classification Confidence Persistence |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001, WP001B |
| Spec references | FR-5, FR-4.5. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Document type is recomputed on every read; it must be persisted once and reused by every consumer.

## Scope
- Add `DocumentType` (string?, max 128) and `ClassificationConfidence` (decimal?, 0.0-1.0) to `DocumentContext`; persist the extended Classification Result (source, timestamp, matched schema).
- Processor writes them from the Classification Result produced by the Classification Engine; `ExtractionPersistenceMapper` unchanged (still copies from classification).
- `OverrideDocumentClassificationCommand` handler writes both fields (`ClassificationSource = ManualOverride`; confidence 1.0 by convention, to be confirmed in D6 review).
- `DocumentMappingProfile.ResolveDocumentType` returns the persisted field (null for non-processed); delete extension/filename fallbacks and duplicate helper in the processor where unused.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs
- src/BoldIdp.Application/MappingProfiles.cs
- src/BoldIdp.Application/Documents.cs
- src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs
- unit tests for mapping and override

## Architecture Requirements
- Reuse: Add the field to the existing `DocumentContext`; reuse `ClassificationResult` for confidence/detail only. Mapping stays in `MappingProfiles`.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Processed invoice has `DocumentType = Invoice` and a confidence in 0.0-1.0 after reload from repository.
- Classification occurs once; no read path classifies.
- No DTO derives type from file name, extension or content type.
- Override changes the persisted field and appends `ClassificationOverridden`.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R4, R11 (see ../risk-assessment.md) (see `../risk-assessment.md`)
- Data: legacy documents have no value until WP010; mapping must tolerate empty (returns null/Unknown per WP007). Migration: in-memory store, no schema migration; a logical column is defined in spec §9 for EF Core.

## R2 Schema Package Impact
- `DocumentType` stored values must belong to the vocabulary that the System Package Library defines (§3.1); the persisted type is the library `DocumentType` key. No package data is stored on the document.

## Rollback Strategy
Revert; field is additive and unused by old code. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
