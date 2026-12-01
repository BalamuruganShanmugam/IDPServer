# WP010 Backfill & Reconciliation

| Field | Value |
|---|---|
| Work Package ID | WP010 |
| Name | Backfill & Reconciliation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P1 |
| Dependencies | WP001, WP001A, WP001B, WP002–WP006 |
| Spec references | FR-11. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Existing documents lack metadata and must be reconciled safely, idempotently and repeatably.

## Scope
- Add a metadata pass to the existing backfill mechanism (`ReviewBackfillService` pattern / hosted service); no new host.
- Selection: DocumentType, ClassificationConfidence, SchemaName or SchemaVersion missing, status not Uploaded/Processing, current tenant.
- Type: stored `ClassificationResult`/extraction type first (`ClassificationSource = Backfill`); else Classification Engine over the **stored** extraction mapped to the Normalized Extraction Result (the provider is never re-invoked); else Unknown, confidence 0. Schema: Schema Resolver. History with `source = backfill`; no status change.
- Config `Processing:MetadataBackfill:Enabled|BatchSize`; per-document try/catch; summary log counts.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Application/Reviews/Creation/ReviewRecordService.cs (or sibling in same namespace)
- src/BoldIdp.Application/Application.cs
- appsettings*.json
- backfill tests

## Architecture Requirements
- Reuse: Extend the existing backfill hosted service/pattern; idempotent, tenant-safe, config-flagged; reuse resolver and persisted fields.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Missing both / one filled / complete untouched.
- Second run: zero writes, zero history entries.
- One failing document does not stop the batch.
- Disabled flag = no writes.
- Extraction provider call count during backfill = 0.
- Never overwrites a `ManualOverride` classification.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R9, R10, R15 (see ../risk-assessment.md) (see `../risk-assessment.md`)
- Data: must never overwrite an existing non-empty value or a manual override. Migration: runs on startup behind a flag.

## R2 Schema Package Impact
- Backfill resolves schema metadata through the same resolver and library; it never creates packages, runs the factory or validator, and writes `SchemaSource = System`.

## Rollback Strategy
Set flag to false; data written is valid metadata. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
