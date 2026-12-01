# S005R Work Package Impact Report (Refinement R1)

Documentation only.

## Updated packages
| WP | Change | Dependency change | Main implementation risk |
|---|---|---|---|
| WP001 | Renamed to Single Extraction Pipeline & Classification Integration (file `WP001-single-extraction-pipeline.md`); reorder pipeline, wire engine, call-count tests | now WP001A, WP001B | Audit-order change (R17) |
| WP002 | Adds ClassificationConfidence and extended Classification Result persistence | + WP001B | Override confidence convention (D6) |
| WP003 | Schema Match Engine + Resolver returning SchemaMetadata; 8-row table incl. Tax Document | unchanged (WP002) | Interface over-build (R16) |
| WP004 | Persists SchemaName, SchemaVersion (1.0), SchemaSource (System) | unchanged | Legacy gap until WP010 |
| WP005 | Metadata guard covers confidence and schema version | unchanged | Highest regression surface (R2, R3) |
| WP006 | Event payloads: confidence, source, schemaVersion; new order (after extraction) | + WP001B | Validator order assumptions (R17) |
| WP007-WP009 | Additional exposed fields (confidence, version) | unchanged | Additive DTO only |
| WP010 | Backfill via stored extraction + engine, never re-invoking provider; confidence/version selection | + WP001A, WP001B | Must not overwrite ManualOverride |

## New packages: recommendation
| WP | Needed? | Recommendation |
|---|---|---|
| WP001A Normalized Extraction Model | Yes | **Create.** Separate from the pipeline because it is a Domain contract plus Infrastructure adapter with its own tests, and gates everything else. |
| WP001B Classification Engine Foundation | Yes | **Create.** Rule engine, vocabulary and ClassificationResult extension are independently testable and replaceable; keeping them out of WP001 keeps the pipeline change small. |

Both are created as `workpackages/WP001A-normalized-extraction-model.md` and `WP001B-classification-engine-foundation.md`.

## Mandatory review outcome
WP001, WP002, WP003, WP004, WP005 and WP010 were updated (objective, scope, dependencies, acceptance, testing/validation, risks). The requested "WP-S005R-01..05, 10" correspond to the repository's `WP001..WP005, WP010`.

## Resulting order
WP001A -> WP001B -> WP001 -> WP002 -> WP003 -> WP004 -> WP005 -> WP006 -> WP007/8/9 -> WP010. Packages and risks R13-R17 are in `risk-assessment.md`.

## R2 Work Package Impact Report (Schema Package Foundation)
| Item | Result |
|---|---|
| Updated packages | WP001 (consumes engine/resolver only), WP001B (rules from ClassifierDefinition, effective threshold, deps WP001E/K), WP002 (vocabulary is library key), WP003 (resolver is a view over library, deps WP001K), WP004 (source/version from package projection), WP005 (guard unaffected), WP006 (package events reserved), WP007-WP009 (no package DTOs), WP010 (resolver/library only) |
| New packages (recommended: create all nine) | WP001C Package, WP001D Schema Def, WP001E Classifier Def, WP001F Mapping Def, WP001G Test Def, WP001H Documentation, WP001I Factory, WP001J Import Validation, WP001K System Template Library |
| Consolidation option | WP001D-H are small, similar contract packages and may be implemented as one batch by one implementer; they stay separate files for traceability and independent rollback. WP001H is lowest priority (P2). |
| Dependency changes | WP001B and WP003 now require WP001K (and WP001E); WP001K requires C-H; WP001I requires K and is validated by J |
| Implementation risks | R18-R25 in `risk-assessment.md`; largest: R23 import safety, R20 keyword quality, R25 duplicate sources |
| Lettering note | Letters follow the requested names; execution order differs (J before I) and is authoritative in `workpackages/README.md` |
