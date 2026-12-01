# S005R Architecture Impact Assessment (Refinement R1)

Produced before any spec, planning or work package edit. Documentation only; no code or runtime change.

## 1. Review results

| Area | Finding | Verdict |
|---|---|---|
| Lifecycle model | `Document.Status` guard, Archived, metadata-before-visibility are unaffected in shape; guard now requires 4 metadata values (type, confidence, schema name, version). | Compatible |
| Domain boundaries | Normalized Extraction Result and Schema Metadata are Domain contracts with no vendor types. Engine, match engine and resolver are Application. Vendor mapping lives in the Infrastructure adapter. | Clean |
| CQRS boundaries | Engine, match engine, resolver and providers run on the command side only (processor, override, backfill). Query handlers read persisted fields. | Compatible; architecture tests extended |
| Event architecture | `DocumentClassified` gains confidence and source; `DocumentSchemaAssigned` gains version. Still realised as history entries; payloads future-publisher compatible. | Compatible |
| Metadata ownership | Application owns classification and schema resolution; provider owns raw extraction; client owns schema configuration (not built). | Corrected (was provider-centric) |
| Schema ownership | Static `System` schemas today; `SchemaSource` reserves `Imported`, `TenantDefined`. | Registry-ready |
| Future Schema Registry | Replaces the `ISchemaMatchEngine` implementation only; `ISchemaResolver` callers and persisted Schema Metadata unchanged. | Aligned |
| Review workflow | Persisted metadata and review snapshot feed a future Review Policy Engine through the existing review determination. | Aligned |

## 2. Specification conflicts found
1. FR-4 ordered detection after OCR and **before** extraction; R1 needs classification **after** the single extraction. Resolved: new order in spec §3.2.
2. FR-4.3 delegated classification to the provider seam; contradicts principle 4. Resolved: provider adapter only normalises.
3. D1 (vendor `DetectDocumentType`) and D4 (ID/Passport schema) became obsolete. Closed.
4. FR-6 mapping lacked Tax Document and mapped ID Card/Passport to the fallback. Resolved: 8-row table.
5. Spec said "no new `ClassificationService`" while R1 introduces an engine. Reconciled: the engine is the single classification component and replaces `BuildClassificationResult`; no second classifier exists.
6. Pre-existing, retained: review queue DTO lacks documentType (WP008); FR-8.2 wording (WP007).

## 3. Future migration risks
- Provider JSON drift (R13); normalized model evolution (R14) - additive-only rule.
- Top-N matches need a later child table; candidate list is the seam.
- Persisting the Normalized Extraction Result later (validation/analytics) is a separate spec.
- EF Core columns grow from 2 to 8 logical columns; all additive and nullable.

## 4. Vendor lock-in risks
Before: classification keyed on a Syncfusion capability that does not exist in the installed version. After: Syncfusion is confined to the extraction adapter. Residual: rule signals depend on the quality of field names produced by the adapter mapping. Mitigation: mapping tests per provider; new provider = new adapter.

## 5. Duplicate responsibilities
- Classification: `BuildClassificationResult` (processor) + `ResolveDocumentType` overloads (processor, mapping profile) -> replaced by one engine and persisted fields.
- Schema: computed in mapping profile -> single resolver.
- Two interfaces (`ISchemaMatchEngine`, `ISchemaResolver`) could overlap; responsibility split: match engine scores and selects, resolver returns `SchemaMetadata` and is the only API callers use.

## 6. Architecture debt
Existing: 12 direct status writers, stage mixing review values, `ClassificationCompleted` without metadata (all remain addressed by WP005/WP006). New debt consciously accepted: static match engine, no persistence of normalized result, winner-only persistence, confidence threshold tuning (D6).

## 7. Scope protection check
Introduced contracts/extension points only: Normalized Extraction Result, Classification Engine, Classification Result, Schema Match Engine, Schema Metadata, validation/review/routing contract statements (§3.3). Not introduced: registry runtime, validation engine, dynamic forms, routing engine, analytics engine, schema publishing, designer. Conclusion: S005R remains a foundation specification.
