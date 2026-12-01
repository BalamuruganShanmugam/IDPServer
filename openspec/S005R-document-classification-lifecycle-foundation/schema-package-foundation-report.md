# S005R Schema Package Foundation Report (Refinement R2)

Documentation only. No code, configuration or runtime behaviour changed.

## 1. Specification updates (`spec.md`)
- Title and flow extended with Schema Package (configuration lookup behind resolution).
- New: FR-7B Schema Package, FR-7C System Schema Package Library, FR-7D Schema Definition, FR-7E Classifier Definition, FR-7F Mapping Definition, FR-7G Test Definition, FR-7H Documentation, FR-7I Default Templates, FR-7J Package Factory, FR-7K Authoring Modes, FR-7L Import Validation, FR-7M Package Metadata, FR-7N Future API Foundations, FR-7O System Template Definitions (8 packages), §3.4 reserved package events.
- Existing FR-4A, FR-6A, FR-7A aligned (rules and mapping come from the library; `SchemaMetadata` is the persisted projection of a package).
- Extension points, logical package model (§9), out-of-scope list, testing, acceptance criteria 15-19 (extensibility renumbered 20-21), decisions D7-D9.

## 2. Planning updates
`planning.md` §15 (all requested strategies), risks R18-R25, gap summary, batches 0a-0f, readiness note. New: `schema-package-gap-assessment.md` (produced first).

## 3. Work package updates
- New (9): WP001C Package, D Schema Def, E Classifier Def, F Mapping Def, G Test Def, H Documentation, I Factory, J Import Validation, K System Template Library. Recommendation: create all; D-H may be implemented as one batch.
- Updated: WP001B (rules from library, deps E/K), WP003 (resolver is a view over library, dep K), WP001, WP002, WP004, WP005, WP006, WP007-WP010 (R2 impact sections), README graph, index and order.
- Execution order: C, D, E, F, G, H, K, J, I, A, B, 001, 002 ... 010.

## 4. Domain model
Domain contracts for package and five definitions; Application interfaces `ISchemaPackageSource`, `ISchemaPackageFactory`, `ISchemaPackageValidator`. Documents persist only `SchemaMetadata`; `PackageId`/`PackageVersion` are not persisted on documents (D8).

## 5. Package model
Aggregate `SchemaPackage` 1..1 schema, 1..1 classifier, 0..n mappings, 0..n tests, 1..1 documentation; metadata per FR-7M; JSON (camelCase) round-trip; packages are configuration assets, not engines.

## 6. Default template strategy
Eight immutable code-defined packages (FR-7O): fields, types, required flags, weighted keywords, threshold 0.70 (fallback 0.50), LLM escalation disabled, SAP mapping complete for Invoice, other ERP mappings and tests placeholders (flagged), generated README.

## 7. Import validation strategy
Pure in-memory validator with coded errors: required files, structure and path safety, JSON, versions, schema/classifier integrity, regex timeout, reference checks, document type integrity, source rules, size/count/depth limits. Invalid packages rejected; imported cannot be `System`.

## 8. Governance
System packages platform-owned, immutable; modification restricted to Schema/Platform Administrators via a future API; sources System, Imported, TenantDefined; authorization and tenant scoping required for any future endpoint.

## 9. Client alignment
Server owns generation, validation, versioning, persistence, execution; client owns rendering, editing, import/export and admin UX. **The client Schema Management Specification was not found in the repository**, so alignment was done against the brief (assumption A-R2-1); re-verify when available.

## 10. Future Schema Registry alignment
The registry replaces `ISchemaPackageSource` with persisted versioned packages; `SchemaMetadata`, classification and persisted document fields are unchanged. Validation, review rules and dynamic forms add optional package parts additively.

## 11. Issues found and resolved
Single source of truth (library vs resolver/engine constants); threshold conflict 0.5 vs 0.70 (D7); SchemaVersion vs PackageVersion (D8); "server executes" vs no execution runtime (contracts and pure logic only); weak default keywords; import attack surface; missing mutable persistence (logical model only).
