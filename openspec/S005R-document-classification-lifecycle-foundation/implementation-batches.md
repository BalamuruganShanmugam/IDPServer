# S005R Implementation Batches
Each batch = one work package file in `workpackages/` (scope, files, acceptance, validation, rollback are detailed there).

| Batch | WP | Scope | Depends on | Key files | Main risk | Rollback |
|---|---|---|---|---|---|---|
| 1 | WP001 | Classification seam, vocabulary normaliser, once-per-run, stop SourceDocumentType overwrite | none | BackgroundDocumentProcessor.cs, Domain.cs (IExtractionProvider), Infrastructure.cs | R1 | revert commit |
| 2 | WP002 | `DocumentContext.DocumentType`, write in processor/override, mapping reads it | 1 | Domain.cs, MappingProfiles.cs, Documents.cs | R4, R11 | revert; field unused |
| 3 | WP003 | Static schema resolver + table tests | 2 | new Application/Processing/DocumentSchemaResolver.cs | none | delete file |
| 4 | WP004 | `DocumentContext.SchemaName`, processor/override write, mapping reads | 2, 3 | Domain.cs, MappingProfiles.cs, Contracts.cs | R4 | revert |
| 5 | WP005 | `Archived`, guarded transition, metadata guard, migrate writers | 2, 4 | Domain.cs, Documents.cs, Processor, ReviewRecordService.cs, MappingProfiles.cs | R2, R3 | revert per writer commit |
| 6 | WP006 | `SchemaAssigned`, status-change/archived events, metadata on classification event | 1, 3, 5 | HistoryEventTypes.cs, Processor, Documents.cs | history order | revert |
| 7 | WP007 | Repository DTOs: schemaName, null for non-terminal, remove fallbacks, filter `Archived` | 2, 4 | Contracts.cs, RepositoryContracts.cs, MappingProfiles.cs, Documents.cs | R4 | revert |
| 8 | WP008 | `Review.SchemaName` snapshot, queue + workspace DTOs | 2, 4 | Review.cs, ReviewQueue.cs, ReviewWorkspace.cs, ReviewRecordService.cs, CreateReview.cs | R5 | revert |
| 9 | WP009 | Viewer DTO metadata | 2, 4 | Contracts.cs, MappingProfiles.cs | low | revert |
| 10 | WP010 | Metadata backfill pass, config flag, idempotency | 1–6 | ReviewRecordService.cs (backfill host) or new method on existing service, Application.cs | R9, R10 | disable flag |

Gate after every batch: build, unit, architecture, integration (baseline in planning.md §8).


## Architecture Refinement R1 changes
Two batches are inserted before Batch 1, and Batch 1 (WP001) is redefined as the single-extraction pipeline.

| Batch | WP | Scope | Depends on | Main risk | Rollback |
|---|---|---|---|---|---|
| 0a | WP001A | Normalized Extraction Result + Syncfusion adapter mapping | none | R13, R14 | revert; unused |
| 0b | WP001B | Classification Engine contract, rule engine, vocabulary, extended ClassificationResult | 0a | R15 | revert; unused |
| 1 (revised) | WP001 | Single extraction, processor reorder, engine wiring, hint preserved | 0a, 0b | R17 | revert commit |
| 2 (revised) | WP002 | DocumentType + ClassificationConfidence persistence | 1 | R4 | revert |
| 3 (revised) | WP003 | Schema Match Engine + Resolver + SchemaMetadata | 2 | R16 | delete files |
| 4 (revised) | WP004 | SchemaName + SchemaVersion + SchemaSource persistence | 2, 3 | R4 | revert |
Batches 5-10 unchanged except for the added fields noted in their work packages. References to `DetectDocumentType` / provider detection in Batch 1 above are obsolete.

## R2 batches (schema package foundation, contracts only)
| Batch | WP | Scope | Depends on | Risk | Rollback |
|---|---|---|---|---|---|
| 0a | WP001C | SchemaPackage, PackageMetadata, versions | none | R18, R19 | delete files |
| 0b | WP001D, WP001E | Schema and Classifier definitions | 0a | R20 | delete files |
| 0c | WP001F, WP001G, WP001H | Mapping, Test, Documentation definitions | 0a, 0b | R21 | delete files |
| 0d | WP001K | System Template Library (8 packages) | 0a-0c | R20, R22, R25 | delete file |
| 0e | WP001J | Import validator | 0a-0c | R23 | delete files |
| 0f | WP001I | Package factory | 0d, 0e | R19 | delete files |
Batches 0a-0f precede Batch 1; WP001B and WP003 now depend on WP001K. Order within 0: C, D, E, F, G, H, K, J, I.
