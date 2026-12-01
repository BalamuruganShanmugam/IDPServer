# WP001K System Template Library Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001K |
| Name | System Template Library Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C, WP001D, WP001E, WP001F, WP001G, WP001H |
| Spec references | FR-7C, FR-7O, D7, D9. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Provide the eight immutable system packages as the single source of truth for type->schema mapping, default fields and default classifier rules.

## Scope
- Static code-defined `SystemSchemaPackageLibrary` implementing `ISchemaPackageSource` (read-only): the 8 FR-7O packages with fields, data types, required flags, keywords, thresholds, SAP mapping example, placeholder mappings for Dynamics365/Oracle/NetSuite/Salesforce, placeholder tests and README.
- Source `System`, SchemaVersion `1.0`, PackageVersion `1.0.0`, Enabled true.
- No mutation API; no persistence.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Application/ (SchemaPackages) or Domain per repo convention
- tests/BoldIdp.UnitTests/SystemSchemaPackageLibraryTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Table-driven test asserts every FR-7O row (document type, schema, fields in order, keywords, threshold; Document Classifier has no keywords and threshold 0.50).
- Every library package passes the validator (WP001J).
- Library is read-only; ID Card -> Identity Documents, Tax Document -> Tax Processing, Passport -> Passport Processing.
- Weak-keyword packages carry weights so a lone weak term cannot exceed the threshold.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R20, R22 (see ../risk-assessment.md). Content owners (D9) must review ERP targets.

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
