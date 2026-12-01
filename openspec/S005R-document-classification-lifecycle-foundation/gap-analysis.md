# S005R Gap Analysis (current implementation vs spec.md)

| # | Gap | Impact | Risk | Recommended resolution | WP |
|---|---|---|---|---|---|
| G1 | No `DocumentContext.DocumentType` field (type lives only in `ClassificationResult`, with fallbacks) | Unstable, recomputed values | Med | Add persisted field, set once in processing | WP002 |
| G2 | No `DocumentContext.SchemaName`; DTO `Schema`/`SchemaName` computed from `SourceDocumentType` | Placeholder schemas shown | Med | Add field, remove computed fallbacks | WP004, WP007 |
| G3 | Classification is extension-based (`PDFDocument` etc.), no provider call; `DetectDocumentType` missing from Syncfusion 34.1.33 | Wrong vocabulary, spec not achievable as written | **High** | Seam on provider abstraction + interim rule classifier (D1) + vocabulary normaliser | WP001 |
| G4 | Processor overwrites `SourceDocumentType` with content type | Upload hint lost | Low | Stop overwriting; keep hint as input only | WP001 |
| G5 | No central schema resolver | Hardcoding risk | Med | Pure static resolver, one table | WP003 |
| G6 | `DocumentStatus.Archived` missing | Lifecycle incomplete | Low | Add `Archived = 6`; update label/filter/KPI switches | WP005 |
| G7 | No transition guard; ~12 direct status writers | Invalid transitions possible | **High** | Guarded method on `DocumentContext`; migrate all writers | WP005 |
| G8 | No metadata-before-visibility guard | Ready/ReviewRequired without metadata | High | Guard in transition method; processor fails document otherwise | WP005 |
| G9 | `ReviewQueueItemDto` has no documentType/schemaName; queue built from `Review` not document | Spec FR-12 unmet | Med | Snapshot `SchemaName` (and type) on `Review` at creation; add to DTOs | WP008 |
| G10 | Viewer DTOs expose computed type, no schema | Spec FR-12 unmet | Low | Add `SchemaName`; read persisted | WP009 |
| G11 | Missing `SchemaAssigned`, `DocumentArchived`, status-change events; `ClassificationCompleted` has no metadata | History incomplete | Low | Extend catalogue and emitters | WP006 |
| G12 | `OverrideDocumentClassificationCommand` updates only `ClassificationResult` | Schema/type drift | Med | Update field, re-resolve schema, history | WP002/WP003 |
| G13 | No document-metadata backfill | Old documents lack metadata | Med | Extend existing backfill host with idempotent pass | WP010 |
| G14 | No architecture test preventing classification in read paths | Regression risk | Med | Add rules to ArchitectureTests | WP001, WP007 |
| G15 | `CurrentStage` includes review values (InReview/Approved/Rejected) | Lifecycle ambiguity | Low | Keep as telemetry; document; no new consumers (FR-3) | WP005 |
| G16 | Review vocabulary differs (NeedsReview vs Pending, Assigned) | Spec wording | Low | D3 default: keep enum, derive Assigned | none |


## Architecture Refinement R1 additions (G3 restated)
G3 is restated: classification must be application-owned over a Normalized Extraction Result; the vendor detection gap is no longer a gap.

| ID | Gap | Impact | Risk | Resolution | WP |
|---|---|---|---|---|---|
| G17 | No provider-independent extraction model | Vendor coupling | High | Normalized Extraction Result + adapter | WP001A |
| G18 | No Classification Engine / confidence | Placeholder types, no confidence | High | Engine contract + rule implementation | WP001B |
| G19 | Classification runs before extraction; no single-extraction guarantee | Hints/extension used, duplicate extraction risk | High | Reorder; call-count tests | WP001 |
| G20 | No Schema Metadata (version, source) or Schema Match Engine seam | Registry would require redesign | Med | `SchemaMetadata`, `ISchemaMatchEngine` | WP003, WP004 |
| G21 | Vocabulary lacks Tax Document; ID Card/Passport map to fallback | Wrong schema | Low | 8-row vocabulary and mapping | WP001B, WP003 |

## R2 gaps (Schema Package Foundation)
Full assessment: `schema-package-gap-assessment.md` (P1-P12). Summary: no package aggregate or metadata (P1, WP001C); no definition contracts (P2, WP001D-H); no system library (P3, WP001K); no factory (P4, WP001I); no import validation (P5, WP001J); duplicate sources of truth (P6, WP001K/WP003); threshold and version ambiguity (P7/P8, D7/D8); governance and API/event reservations (P9/P10); weak keywords and import safety (P11/P12).
