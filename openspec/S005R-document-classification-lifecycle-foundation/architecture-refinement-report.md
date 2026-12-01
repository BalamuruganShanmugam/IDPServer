# S005R Architecture Refinement Report (R1)

Status: specification, planning and work package governance artifacts updated. No code, configuration or runtime behaviour changed.

## 1. Architecture review findings
See `architecture-impact-assessment.md`. Key: classification was provider-centric and ordered before extraction; the vendor detection API assumed by the spec does not exist; ownership is now application-first.

## 2. Specification updates (`spec.md`)
- §1.1 ownership principles; Purpose and target flow.
- §2 Background: provider-detection assumption removed; application-owned classification documented.
- FR-4 renamed Document Classification (no extension/hint/MIME/name; evaluates fields, tables, entities, metadata, business signals; output `ClassificationResult`).
- New FR-4A Classification Engine, FR-4B Normalized Extraction Model, FR-4C Classification Result Contract.
- FR-5 persists DocumentType and ClassificationConfidence; classify once; no read-time classification.
- FR-6 renamed Schema Resolution with the 8-row table (Tax Processing, Identity Documents, Passport Processing added); new FR-6A Schema Match Engine.
- FR-7 persists SchemaName and SchemaVersion (default 1.0); new FR-7A Schema Metadata Contract (SchemaName, SchemaVersion, SchemaSource).
- §3.1 vocabulary governance; §3.2 single extraction architecture; §3.3 extension point governance.
- FR-8, FR-10, FR-11, FR-12, §6.1, §7, §8, §9, §11, §12, §13, §14, §15 aligned. D1 and D4 closed; D6 added.

## 3. Planning updates (`planning.md` and companions)
Current state, reuse analysis, dependency matrix, CQRS, domain events, data model, implementation strategy, validation strategy and readiness revised. `gap-analysis.md` (G17-G21), `risk-assessment.md` (R1 retired, R13-R17), `implementation-batches.md`, `planning-readiness.md`, `readiness-assessment.md`, governance and alignment reports annotated.

## 4. Work package updates
See `work-package-impact-report.md`. New: WP001A, WP001B. Changed: WP001 (renamed), WP002-WP010, README graph and index.

## 5. Classification architecture
Extraction (once) -> Normalized Extraction Result -> `IClassificationEngine` (rule-based now, AI later) -> Classification Result (type, confidence, matched schema, timestamp, source, candidates) -> persisted once, reused by Repository, Review Queue, Viewer, History, Analytics.

## 6. Schema resolution
`ISchemaResolver` -> `ISchemaMatchEngine` (static mapping) -> `SchemaMetadata` (name, version 1.0, source System). Override and backfill reuse the same path.

## 7. Data model
New logical columns: ClassificationConfidence, ClassificationSource, ClassificationTimestamp, SchemaVersion, SchemaSource (plus SchemaName, DocumentType from before); Review snapshot gains SchemaVersion. Top-N matches: not stored; candidate list and a later `DocumentClassificationMatch` table are the seam.

## 8. Extension point governance
| Now | Future |
|---|---|
| Rule-based Classification Engine | AI Classification Engine |
| Static Schema Match Engine/Resolver | Schema Registry Runtime |
| Validation contract | Validation Rules Engine |
| Review decision contract | Review Policy Engine |
| Workflow metadata | Workflow Routing Engine |
Future engines replace implementations behind contracts; the Normalized Extraction Result, Classification Result and Schema Metadata contracts change only additively.

## 9. Future Schema Registry alignment
The registry swaps the Schema Match Engine implementation; persisted Schema Metadata already carries version and source (`Imported`, `TenantDefined` reserved). Schema configuration, administration and field/rule definitions stay client-owned and out of S005R.

## 10. Verification
Obsolete-architecture grep: `DetectDocumentType` remains only in struck-through/superseded notes and historical governance text, each marked superseded by R1. Success criteria items are covered by spec FR-4A/4B/4C, FR-6A, FR-7A, §3.1-3.3.

## 11. Open items
D6 confidence threshold (default 0.5); D2, D3, D5 unchanged. Implementation needs tracking IDs and the Context Gate per task.
