# WP001F Mapping Definition Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001F |
| Name | Mapping Definition Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C, WP001D |
| Spec references | FR-7F. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Define `mappings/*.json` so ERP field mappings are configuration assets tied to schema fields.

## Scope
- `MappingDefinition` (Destination enum SAP, Dynamics365, NetSuite, Oracle, Salesforce, Custom) and `MappingEntry` (SchemaField, TargetField, Transform: none, dateISO, currency, lookup, uppercase, trim, custom), optional `placeholder` flag.
- Reference check: each `SchemaField` exists in the `SchemaDefinition`.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/ (SchemaPackages)
- tests/BoldIdp.UnitTests/MappingDefinitionTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- All destinations and transforms representable.
- Unknown schema field reference detected.
- No transform is executed anywhere (architecture/unit test: contract types have no behaviour beyond validation).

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
