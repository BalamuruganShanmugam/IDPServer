# WP001D Schema Definition Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001D |
| Name | Schema Definition Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C |
| Spec references | FR-7D. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Define the `schema.json` contract so field structure is server-owned and renderable by the client without client-side structure invention.

## Scope
- `SchemaDefinition`, `FieldDefinition` (Name, DataType, Required, Hints, Pattern, AllowedValues, DisplayOrder) and the data type enum.
- Self-consistency checks (unique names, unique display order, regex syntax) exposed as pure functions reused by WP001J.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/ (SchemaPackages)
- tests/BoldIdp.UnitTests/SchemaDefinitionTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Contract holds all FR-7D attributes.
- Duplicate field names (case-insensitive) and invalid regex detected.
- No validation-rule execution exists.
- JSON round-trip.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R19, R21 (see ../risk-assessment.md).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
