# WP003 Schema Resolution

| Field | Value |
|---|---|
| Work Package ID | WP003 |
| Name | Schema Resolution |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP002, WP001K (R2) |
| Spec references | FR-6, FR-6A, FR-7A. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed) |

## Business Objective
Schema resolution must be application-owned, centralized and replaceable. It maps `DocumentType` to Schema Metadata through a Schema Match Engine contract that the future Schema Registry runtime replaces without redesign.

## Scope
- Add `ISchemaMatchEngine` (evaluation, rule evaluation, match scoring, classification support) with a static-mapping implementation; add `ISchemaResolver` / `DocumentSchemaResolver.Resolve(string? documentType)` returning `SchemaMetadata` (Domain value object: `SchemaName`, `SchemaVersion` = `1.0`, `SchemaSource` = `System`). No V2 naming.
- Table: Invoice->Invoice Processing, Purchase Order->Purchase Orders, Bank Statement->Bank Statements, Receipt->Receipt Processing, Tax Document->Tax Processing, ID Card->Identity Documents, Passport->Passport Processing, Unknown/other->Document Classifier; case-insensitive, null-safe.
- XML documentation: the match engine is the seam for the future Schema Registry; schema configuration stays client-owned.

## Out Of Scope
schema registry, field/validation rules, dynamic forms, workflow routing, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/Domain.cs (SchemaMetadata)
- src/BoldIdp.Application/Processing/DocumentSchemaResolver.cs (new)
- src/BoldIdp.Application/Processing/ (ISchemaMatchEngine + static implementation)
- tests/BoldIdp.UnitTests/DocumentSchemaResolverTests.cs (new)

## Architecture Requirements
- Reuse: pure, I/O-free static implementation behind two small interfaces (needed for the registry seam); DI registration as singletons; no SchemaResolverV2.
- Governance: minimal diff, test first, no V2 types/APIs/DTOs/events, public API additions additive and XML-documented, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- All 8 table rows asserted; null/empty/whitespace/unknown-case input -> Document Classifier; version `1.0` and source `System` on every result.
- Resolver and match engine have no I/O and are not referenced from query handlers (architecture test).
- Swapping the match engine implementation requires no change in resolver callers (test with a fake engine).

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R11, R16 (see `../risk-assessment.md`)

## R2 Schema Package Impact
- The resolver and Schema Match Engine become views over the System Package Library (`ISchemaPackageSource`, WP001K); the hard-coded mapping table is removed from code and a test asserts the FR-6 table equals the library.
- Resolution returns `SchemaMetadata` projected from the matched `SchemaPackage` (name, version, source).
- Disabled packages (`Enabled = false`) fall through to Document Classifier.
- Dependencies now: WP002, WP001K.

## Rollback Strategy
Delete the new files. Each WP is an independent commit set; revert restores the previous behavior without data loss (fields are additive).
