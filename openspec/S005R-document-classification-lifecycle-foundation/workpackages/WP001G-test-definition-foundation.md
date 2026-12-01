# WP001G Test Definition Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001G |
| Name | Test Definition Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C, WP001D |
| Spec references | FR-7G. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Define `tests/*` so expected classification and extraction outcomes travel with the package.

## Scope
- `TestDefinition`: SampleFile (name reference only), ExpectedClassification, ExpectedSchema, ExpectedFields, ExpectedJson.
- Reference check: ExpectedFields exist in the schema; ExpectedClassification and ExpectedSchema equal the package identity.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/ (SchemaPackages)
- tests/BoldIdp.UnitTests/TestDefinitionTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Contract holds all FR-7G attributes; no binary asset embedded.
- Mismatching expectations detected.
- No test runner exists.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R21 (see ../risk-assessment.md).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
