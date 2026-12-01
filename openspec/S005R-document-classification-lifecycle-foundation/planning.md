# S005R Planning: Document Classification & Lifecycle Foundation

Input: `spec.md` (approved, refined by architecture refinement R1: schema-driven classification). Output: planning artifacts only. No source or migration change.
Companion files: `gap-analysis.md`, `implementation-batches.md`, `risk-assessment.md`, `planning-readiness.md`, `workpackages/WP001A, WP001B, WP001…WP010`, `architecture-impact-assessment.md`, `work-package-impact-report.md`, `architecture-refinement-report.md`.
Evidence below was read from the repository on the working branch (file:line references are approximate and must be re-verified at implementation start).

## 1. Current State Assessment

### 1.1 Lifecycle
- `DocumentStatus` (Domain.cs): Uploaded 0, Processing 1, ReviewRequired 2, Completed 3, Failed 4, Ready 5. No `Archived`.
- `DocumentStatus` is written by direct assignment in at least 12 places: `BackgroundDocumentProcessor` (Ready, ReviewRequired, Processing, Failed), `Documents.cs` (Processing x2, Completed, ReviewRequired x2), `ReviewRecordService` (reconciliation sets ReviewRequired) and the `DocumentContext` constructor (Uploaded). No transition guard exists.
- `ProcessingStage` mixes processing and review values (InReview, Approved, Rejected, ValidationRequired). Used as telemetry in the processor; S-00DS already removed it from KPIs, filters and `ResolveState`.

### 1.2 Metadata and classification flow
- `BackgroundDocumentProcessor.ProcessDocumentAsync`: Processing → OCR → `ClassificationStarted` → `BuildClassificationResult` → `ClassificationCompleted` → Extraction → review decision. The classification step already exists and is audited, but:
  - `legacyDocument.SourceDocumentType = ResolveDocumentType(document)` (processor ~l.147) overwrites the upload hint with the **content type** (e.g. `application/pdf`), so the hint is lost.
  - `BuildClassificationResult` derives the type from that hint or the file extension (`PDFDocument`, `ImageDocument`, `GeneralDocument`) with fixed confidence 0.9/0.95 and model "Bold-IDP-Classifier". It never calls any provider.
- `DocumentContext.ClassificationResult` holds type, confidence, model, candidates; it is the only persisted classification data. There is **no** `DocumentContext.DocumentType` or `SchemaName` field.
- No vendor type-detection API exists in `Syncfusion.SmartDataExtractor.Net.Core` 34.1.33 and none is needed: under R1 classification is application-owned. `SyncfusionDocumentExtractionProvider` calls `DataExtractor.ExtractDataAsJson`; its output is provider-shaped and there is no Normalized Extraction Result.
- Current order classifies **before** extraction; R1 requires extraction (once) -> normalise -> classify -> resolve.
- `ExtractionPersistenceMapper` copies `DocumentContext.ClassificationResult.DocumentType` into `DocumentExtraction.DocumentType`.
- `ReviewRecordService.ToEvent` reads `ClassificationResult.DocumentType` (default "Unknown") for `ExtractionCompletedEvent`; `Review.DocumentType` is persisted on the review.

### 1.3 DTO exposure
| Surface | DocumentType | SchemaName / Schema |
|---|---|---|
| `DocumentInboxItemDto` (repository grid) | yes, `MappingProfiles.ResolveDocumentType` (ClassificationResult → SourceDocumentType → file name) | `Schema` computed from SourceDocumentType |
| `DocumentRepositoryDto` | yes | `SchemaName` computed |
| `DocumentViewerMetadataDto`, `DocumentStatusDto`, `DocumentClassificationDto`, `DocumentSummaryDto`, `ClassificationSummaryDto` | yes (computed) | no |
| `DocumentReviewDto`, `ReviewWorkspaceReviewDto` | yes (from `Review.DocumentType`) | no |
| `ReviewQueueItemDto` | **no** | **no** |
| `DocumentInvestigationDto` / `RepositoryContracts` | check at WP007 | check at WP007 |

### 1.4 History
`DocumentContext.AddAudit(action, actor, correlationId, metadata, occurredAtUtc)` plus `HistoryEventTypes` catalogue (ClassificationStarted/Completed/Failed/Overridden, ProcessingStarted/Completed/Failed, ReviewRequired, etc.). Canonical history query serves repository and review. `ClassificationCompleted` is emitted without metadata. No `SchemaAssigned`. `RepositoryInvestigation` consistency validator requires ClassificationStarted/Completed pairs.

### 1.5 Backfill and hosting
`ReviewBackfillService` + `ReviewBackfillHostedService` (registered in `Application.cs`) run the review record/status reconciliation at startup. `BackgroundDocumentProcessor` is a hosted service consuming a queue. In-memory repositories only; no EF Core.

### 1.6 Review module
`ReviewStatus` = NeedsReview, InReview, Approved, Rejected. Assignment is `Review.AssignedTo`. `IExtractionSchemaService.GetSchemaAsync(documentType)` has only a placeholder implementation (returns null) and is a different concept from `SchemaName`.

### 1.7 Reusable components
`DocumentContext` + `AddAudit`; `HistoryEventTypes`; `ClassificationResult`; processor pipeline; `OverrideDocumentClassificationCommand`; `DocumentMappingProfile`; backfill hosted-service pattern; `ReviewRecordService`; existing DTOs; ArchitectureTests project.

### 1.8 Technical debt and risks found
- Direct status writers (no guard); duplicate `ResolveDocumentType` overloads in processor and mapping profile; extension-based placeholder types; `SourceDocumentType` overwrite; stage values mixing review; `ClassificationCompleted` lacking metadata; review queue DTO lacks metadata.

## 2. Gap Analysis
See `gap-analysis.md` (G1–G16 with impact, risk, resolution).

## 3. Reuse Analysis
| Component | Decision |
|---|---|
| `DocumentContext` | Enhance: add `DocumentType`, `ClassificationConfidence`, `SchemaName`, `SchemaVersion`, `SchemaSource`, guarded transition method |
| `DocumentStatus` | Enhance: add `Archived = 6` |
| `BackgroundDocumentProcessor` | Enhance: single extraction, normalise, Classification Engine, Schema Resolver, guarded transitions |
| `ClassificationResult` | Extend (type, confidence, matched schema, timestamp, source, candidates); source for the persisted fields |
| `IExtractionProvider` | Enhance: adapter maps raw output to `NormalizedExtractionResult` (new Domain model); provider no longer classifies |
| Classification Engine (`IClassificationEngine`) | **New**, rule-based, Application; seam for AI engine |
| Schema Resolver + Schema Match Engine (`ISchemaResolver`, `ISchemaMatchEngine`) | **New**, static implementations in Application (no V2); seam for future Schema Registry; returns `SchemaMetadata` |
| `HistoryEventTypes` | Enhance: `SchemaAssigned`, optional `DocumentStatusChanged`, `MetadataBackfilled` |
| `AddAudit` / canonical history | Reuse |
| `OverrideDocumentClassificationCommand` | Enhance: re-resolve schema, write new field |
| `DocumentMappingProfile`, DTOs | Enhance; remove computed fallbacks |
| `ReviewQueueItemDto`, viewer DTO | Enhance (add fields) |
| Backfill hosted pattern | Reuse pattern, add one pass in the existing service/host |
| ArchitectureTests | Enhance with new rules |
| Workflow engine | Not present as a separate component; the processor is the workflow. Reuse |
| New persistence/event bus/audit framework | None |

## 4. Dependency Matrix
| Capability | Upstream | Downstream | External |
|---|---|---|---|
| WP001A Normalized Extraction Model | `IExtractionProvider` seam | WP001B, WP001 | Syncfusion `ExtractDataAsJson` (extraction only) |
| WP001B Classification Engine Foundation | WP001A | WP001, WP002, WP006, WP010 | none |
| WP001 Single Extraction Pipeline | WP001A, WP001B | WP002, WP003, WP006 | none |
| WP002 DocumentType persistence | WP001 | WP003, WP005, WP007–WP010 | none |
| WP003 Schema resolution | WP002 vocabulary | WP004, WP010 | none (future registry) |
| WP004 SchemaName persistence | WP002, WP003 | WP005, WP007–WP010 | none |
| WP005 Lifecycle sync | WP002, WP004 (metadata guard) | WP006, WP007 | none |
| WP006 History | WP001, WP003, WP005 | WP010 | audit-history spec |
| WP007 Repository API | WP002, WP004 | none | none |
| WP008 Review API | WP002, WP004 | none | S-004R contracts |
| WP009 Viewer API | WP002, WP004 | none | none |
| WP010 Backfill | WP001–WP006 | none | existing data store (in-memory) |
Critical path: WP001A → WP001B → WP001 → WP002 → WP003 → WP004 → WP005 → WP006 → WP010. WP007–WP009 can run in parallel after WP004.

## 5. CQRS Impact Report
| Item | Impact |
|---|---|
| Commands | `OverrideDocumentClassificationCommand` handler: write DocumentType/ClassificationSource, re-resolve Schema Metadata, history. Upload/Reprocess/Approve/Reject commands (Documents.cs) use the guarded transition instead of direct assignment. Processing pipeline (internal command side): new steps. |
| Queries | `GetDocuments`, `GetDocumentDetail`, `GetDocumentRepository`, `GetDocumentViewer…`, `GetReviewQueue`, `GetReviewWorkspace`: mapping reads persisted fields only; none receives the Classification Engine, Schema Match Engine, Schema Resolver or an extraction provider. |
| Handlers | Mapping in `DocumentMappingProfile`; review queue projection must join document metadata (see G9). |
| Pipelines | Validators unchanged; override validator unchanged. |
| Domain services | Normalized Extraction Result and Schema Metadata contracts and the transition guard (Domain); Classification Engine and Schema Resolver/Match Engine (Application, command side only). |
| Risks | Review queue is built from `Review`, not `DocumentContext`; adding `schemaName` needs either storing it on `Review` at creation or a document lookup per page (decision in WP008, default: store `SchemaName` on `Review` at creation, snapshot semantic). |

## 6. Domain Event Plan
Events are realised as history entries (spec §8). Existing: ClassificationStarted/Completed/Failed/Overridden, ProcessingStarted/Completed/Failed, ReviewRequired.
| Event | Reuse? | Publisher | Consumers | Payload | Compat |
|---|---|---|---|---|---|
| DocumentClassified | Reuse `ClassificationCompleted` | Processor, override, backfill | History, repository | documentType, classificationConfidence, classificationSource (Engine, ManualOverride, Backfill) | additive metadata |
| SchemaAssigned | New constant | Processor, override, backfill | History | schemaName, schemaVersion, documentType, source | new type; consistency validator unaffected (warnings only) |
| DocumentStatusChanged | New only if no constant fits | Transition method | History, reconciliation | from, to, reason | additive |
| DocumentReviewRequired | Reuse `ReviewRequired` | Processor | History, queue | reasons | none |
| DocumentCompleted | Reuse `ProcessingCompleted` / completion audit | Approve path | History | decision | none |
| DocumentFailed | Reuse `ProcessingFailed` | Processor | History | stage, error | none |
| DocumentArchived | New (`DocumentArchived`) | Archive path (no trigger in this phase) | History | from | additive |
No outbox/bus change. A future publisher reuses names and payload.

## 7. Data Model Impact Report
| Item | Change | Reason | Impact | Migration |
|---|---|---|---|---|
| `DocumentContext.DocumentType` | add string? | persisted classification | all DTO mapping | additive nullable column (later) |
| `DocumentContext.ClassificationConfidence`, `ClassificationSource`, `ClassificationTimestamp` | add | persisted Classification Result | DTO mapping, history | additive nullable columns |
| `DocumentContext.SchemaName`, `SchemaVersion` (default 1.0), `SchemaSource` (System) | add | persisted Schema Metadata | same | additive nullable columns |
| Top-N matches | not stored; candidate list is the seam | multi-match readiness | none now | later child table `DocumentClassificationMatch` |
| `DocumentStatus.Archived` | add 6 | lifecycle | status switches (labels, filters, KPIs) | none; enum int |
| `Review.SchemaName`, `Review.SchemaVersion` | add (snapshot) | queue exposure without join | review DTOs | additive nullable column |
| `HistoryEventTypes` | + SchemaAssigned, DocumentStatusChanged?, DocumentArchived, MetadataBackfilled | history | catalogue tests | none |
| DTOs | add `schemaName`, `documentType` where missing | exposure | additive JSON | none |
| `SourceDocumentType` | stop overwriting with content type | preserve hint | processor | none |
| Indexes | (TenantId,Status),(TenantId,DocumentType),(TenantId,SchemaName) | filtering | logical | with EF Core |
No migrations are created (none exist; EF Core absent).

## 8. Implementation Strategy
Principles: reuse, no V2, no duplicate DTOs/events/services, backward compatible, test first from the spec.
1. **Contracts first (WP001A, WP001B):** Normalized Extraction Result in Domain with the Syncfusion adapter mapping; Classification Engine contract and rule-based implementation; vocabulary normaliser. No pipeline change yet.
2. **Pipeline (WP001):** single extraction, reorder processor (extract -> classify -> resolve), stop overwriting `SourceDocumentType`.
3. **Persist (WP002/WP004):** add type, confidence and schema metadata fields, write them in the processor, switch mapping to read them.
4. **Resolve (WP003):** Schema Match Engine + Schema Resolver and table tests; wire in processor and override.
5. **Lifecycle (WP005):** introduce guarded transition on `DocumentContext`, move all direct writers onto it, add `Archived`, metadata guard.
6. **History (WP006):** emit events with metadata at the right moments, ordered.
7. **Expose (WP007–WP009):** DTO additions and mapping cleanup.
8. **Backfill (WP010)** last, once all writers are consistent.
Integration points: processor, `DocumentMappingProfile`, `Documents.cs` handlers, `ReviewRecordService`, `Application.cs` DI.
Validation: unit/integration/architecture suites after every batch; baseline = 480 unit, 2 architecture, 119 integration pass (4 `ApiSmokeTests` pre-existing failures, ask-user policy applies).
Rollback: each WP is an independent commit; fields are additive so reverting code leaves harmless data; no destructive step exists. Feature flag `Processing:MetadataBackfill:Enabled` guards the only bulk write.

## 9. Implementation Batches
See `implementation-batches.md` (12 batches mapped to WP001A, WP001B, WP001–WP010 with scope, dependencies, files, risks, acceptance, validation, rollback).

## 10. Work Packages
`workpackages/WP001-document-type-detection.md` … `WP010-backfill-reconciliation.md`.

## 11. Validation Strategy
| Area | Approach |
|---|---|
| Unit | Normalized Extraction mapper, Classification Engine rules/determinism/ignores name-extension-MIME-hint, Schema Match Engine, resolver table (8 rows), vocabulary normaliser, transition table, metadata guard, Archived read-only, processor invoice and PO scenarios, call-count of extraction = 1 and classifier = 1 |
| Integration | WebApplicationFactory: upload → processed document shows metadata on repository, review queue, viewer; override re-resolves schema; filters/KPIs unaffected by CurrentStage |
| Lifecycle | exhaustive transition matrix test (all 7x7 pairs) |
| History | order Classified → SchemaAssigned → ReviewRequired/Ready; metadata keys; idempotent backfill adds none on second run |
| Repository / Review / Viewer | JSON contains `documentType`/`schemaName`; `Schema` alias equals `schemaName` |
| Backfill | missing both, missing one, complete untouched, repeat = 0 writes, one failing document isolated |
| Architecture | query handlers and controllers do not reference classifier/resolver; no `*V2` types; Domain does not reference Application |
| Regression | full suites; Swagger additive-only check |

## 12. Risk Register
See `risk-assessment.md` (R1–R25).

## 13. Readiness Assessment
See `planning-readiness.md`. Verdict: **Ready for implementation start** after the user confirms D6 (default accepted) and tracking IDs exist. D1 and D4 are closed by R1; the former provider-dependency blocker is removed because classification no longer depends on a vendor API.

## 14. Stop-condition check
- Ownership conflict: none. Architecture conflict: none. Duplicate implementation: none planned.
- Architecture refinement R1 conflicts resolved: see `architecture-impact-assessment.md`.
- Lifecycle ambiguity: D5 (Ready→Completed trigger) remains; WP005 follows the spec default (existing completion paths only).
- Specification conflict (two, recorded, spec not edited): (a) spec FR-12 says `documentType` is already on the review queue contract; the queue item DTO has neither field. WP008 treats this as an additive change. (b) spec FR-8.2 wording on hiding non-metadata documents is ambiguous; WP007 implements "expose null for non-terminal states" (the clearer clause).
- Governance violation: none.

## 15. R2 Schema Package Foundation Plan
Assessment: `schema-package-gap-assessment.md`. Report: `schema-package-foundation-report.md`. Contracts only; no registry, persistence, API or execution.

### 15.1 Current State Assessment (R2)
No package aggregate, definition contracts, system library, factory or import validation exist. Classification rules and the type->schema mapping are planned (R1) as code constants in WP001B/WP003. The client Schema Management specification is not in the repository (assumption A-R2-1).

### 15.2 Gap Analysis
P1-P12 in `schema-package-gap-assessment.md`; R2 gap summary appended to `gap-analysis.md`.

### 15.3 Package Generation Strategy
`ISchemaPackageFactory` (pure, injected clock/id) copies library defaults into a new `SchemaPackage` with all five artifacts; output must pass `ISchemaPackageValidator`. The client never generates structure. (WP001I)

### 15.4 Schema Template Strategy
Eight system packages defined in spec FR-7O (fields in display order, types, required flags). Held in a static immutable `SystemSchemaPackageLibrary` behind `ISchemaPackageSource`. (WP001D, WP001K)

### 15.5 Classifier Template Strategy
Weighted keywords, threshold 0.70 (fallback 0.50), LLM escalation disabled. Engine reads these via the library; effective threshold = max(package, global floor) (D7). Weak generic keywords cannot decide alone. (WP001E, WP001B)

### 15.6 Mapping Template Strategy
SAP example complete for Invoice; Dynamics365, Oracle, NetSuite, Salesforce placeholders marked `placeholder: true`; no execution. (WP001F)

### 15.7 Test Asset Strategy
One placeholder `TestDefinition` per package (expected classification, schema, required fields, JSON skeleton). No runner, no embedded binaries. (WP001G)

### 15.8 Documentation Strategy
Generated README per package with the FR-7H sections; inert text, versioned with the package. (WP001H)

### 15.9 Package Governance
System packages are platform-owned and immutable at runtime; modification limited to Schema Administrators and Platform Administrators via a future API (FR-7N); sources System, Imported, TenantDefined; imported never overwrites system.

### 15.10 Domain Model Plan
Domain: `SchemaPackage`, `PackageMetadata`, `SchemaDefinition`, `FieldDefinition`, `ClassifierDefinition`, `MappingDefinition`, `TestDefinition`, `SchemaDocumentation`, `SchemaSource`. Application: `ISchemaPackageSource`, `ISchemaPackageFactory`, `ISchemaPackageValidator`, `SystemSchemaPackageLibrary`. `DocumentContext` stores only `SchemaMetadata`.

### 15.11 API Foundation Plan
Reserved only (FR-7N): `/api/schema-packages/...`; no controllers. Reserved events: SchemaPackageCreated, SchemaPackageImported, SchemaPackageExported, ClassifierUpdated, DocumentationUpdated (no constants).

### 15.12 Validation Strategy
Unit: library table (8 rows), factory completeness, validator negatives per rule (traversal, size, depth, regex, references, versions, type integrity), JSON round-trip, resolver/engine equal library. Architecture: no vendor/Api references in package types, no package controllers, factory/validator not used in query handlers, no mapping literals outside the library.

### 15.13 Risk Assessment
R18-R25 in `risk-assessment.md`.

### 15.14 Readiness Assessment
Ready after D6 confirmation, tracking IDs and D9 content owner named (D9 may use placeholders). Order: WP001C, D, E, F, G, H, K, J, I, then R1 order.
