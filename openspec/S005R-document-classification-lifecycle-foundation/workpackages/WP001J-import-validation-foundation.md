# WP001J Import Validation Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001J |
| Name | Import Validation Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C, WP001D, WP001E, WP001F, WP001G, WP001H |
| Spec references | FR-7L, FR-7K. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Reject malformed or unsafe packages before any future import or registry use.

## Scope
- `ISchemaPackageValidator.Validate(...)` returning a result with coded errors (no exceptions for invalid input).
- Rules per FR-7L: required files, structure, JSON, versions, schema/classifier integrity, regex compiled with timeout, mapping and test references, document type integrity (vocabulary, equal across files), `Imported` never `System`, safety limits from `Processing:SchemaPackage:Limits:*`.
- No file system or archive extraction here: validator takes an in-memory file set.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Application/ (SchemaPackages)
- appsettings*.json (limits only)
- tests/BoldIdp.UnitTests/SchemaPackageValidatorTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- One negative test per rule, including `../` path, duplicate entries, oversized and deeply nested JSON, catastrophic regex.
- Valid library packages pass.
- No code executed; no network.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R23 (security, see ../risk-assessment.md).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
