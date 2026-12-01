# WP006 History Integration

| Field | Value |
|---|---|
| Work Package ID | WP006 |
| Name | History Integration |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P1 |
| Dependencies | WP001, WP001B, WP003, WP005 |
| Spec references | FR-10. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Classification, schema assignment and lifecycle transitions must appear in the existing canonical history so the audit trail explains the metadata.

## Scope
- Add constants `SchemaAssigned`, `DocumentArchived` (and `DocumentStatusChanged` only if no existing constant covers Ready/Completed) to `HistoryEventTypes`.
- `ClassificationCompleted` gets metadata documentType, classificationConfidence, classificationSource (Engine|ManualOverride|Backfill); `SchemaAssigned` gets schemaName, schemaVersion, documentType, source. Payload names match the domain events in spec §8.
- Order in processor: ProcessingStarted → Extraction (once) → ClassificationStarted → ClassificationCompleted → SchemaAssigned → → ReviewRequired/Ready/Failed.
- Override emits ClassificationOverridden with old/new type and schema.
- Check `RepositoryInvestigation` consistency validator and history export/category mapping still pass.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/HistoryEventTypes.cs
- src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs
- src/BoldIdp.Application/Documents.cs
- src/BoldIdp.Application/RepositoryInvestigation.cs
- history tests

## Architecture Requirements
- Reuse: Add constants to `HistoryEventTypes` and emit through `DocumentContext.AddAudit`; no new audit framework or event bus. Domain-event guidance: see planning.md §6.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions are additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: runs on branch `IDP-<ID>` with commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- History for an invoice shows Document Classified (Invoice) with confidence, then Schema Assigned (Invoice Processing, 1.0).
- Each transition produces one entry with from/to.
- No second audit framework; existing history endpoint returns the new events with category Workflow.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
history ordering (see ../risk-assessment.md) (see `../risk-assessment.md`)


## R2 Schema Package Impact
- Package events (`SchemaPackageCreated`, `SchemaPackageImported`, `SchemaPackageExported`, `ClassifierUpdated`, `DocumentationUpdated`) are reserved names only; add no constants or emitters.

## Rollback Strategy
Revert; constants additive. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
