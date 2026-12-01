# WP001I Package Factory Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001I |
| Name | Package Factory Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001K |
| Spec references | FR-7I, FR-7J. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Generate complete default packages server-side so the client never creates structure.

## Scope
- `ISchemaPackageFactory.Create(documentType, schemaName)`: pure, clock injected, no I/O; copies library defaults into a new package (`PackageId`, timestamps) with all five artifacts.
- Unknown document type -> Document Classifier defaults or a clear failure result (choose in implementation; document in XML docs).

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Application/ (SchemaPackages)
- tests/BoldIdp.UnitTests/SchemaPackageFactoryTests.cs (new)
- DI registration in Application.cs

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Output contains schema, classifier, mappings, tests, README and metadata.
- Output passes validator.
- Deterministic given clock and id generator.
- Not referenced from query handlers or controllers (architecture test).

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R19 (see ../risk-assessment.md).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
