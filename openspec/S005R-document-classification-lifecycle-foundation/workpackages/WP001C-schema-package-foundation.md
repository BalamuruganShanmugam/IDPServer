# WP001C Schema Package Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001C |
| Name | Schema Package Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | None |
| Spec references | FR-7B, FR-7M, §9. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Introduce the `SchemaPackage` aggregate and `PackageMetadata` so schema assets have one governed identity aligned with `SchemaMetadata`.

## Scope
- Domain contracts: `SchemaPackage`, `PackageMetadata`, `SchemaSource` (System, Imported, TenantDefined; shared with `SchemaMetadata` from WP003/WP004), `PackageId`.
- `PackageVersion` (semver) and `SchemaVersion` (major.minor) value rules (D8).
- Projection `SchemaPackage -> SchemaMetadata`.
- Stable camelCase JSON representation.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/ (new SchemaPackages folder or file per repo convention)
- tests/BoldIdp.UnitTests/SchemaPackageTests.cs (new)
- tests/BoldIdp.ArchitectureTests (no vendor/Api reference)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Package carries all FR-7B/7M fields; projection to `SchemaMetadata` is lossless.
- JSON round-trip equality.
- Invalid version strings rejected by the value rules.
- No dependency on Infrastructure, Api or vendor types (architecture test).

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R18, R19 (see ../risk-assessment.md). Version-meaning confusion (D8).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
