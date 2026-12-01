# S005R Work Packages: Index and Dependency Graph

Parent: `../spec.md`. Planning: `../planning.md`. Planning only; no code was changed.

## Dependency graph (actual hard dependencies)

```text
R2 package foundation (configuration contracts, no runtime):
WP001C Schema Package ─┬─> WP001D Schema Definition ─┐
                       ├─> WP001E Classifier Def. ───┤
                       ├─> WP001F Mapping Def. ──────┤──> WP001K System Template Library ─┬─> WP001I Package Factory
                       ├─> WP001G Test Def. ─────────┤                                    └─> (feeds WP001B, WP003)
                       └─> WP001H Documentation ─────┘
WP001C..WP001H ───────────────────────────────────────> WP001J Import Validation (validates library + factory output)

WP001A Normalized Extraction Model
  └─> WP001B Classification Engine Foundation
        └─> WP001 Single Extraction Pipeline & Classification Integration
              └─> WP002 DocumentType & Confidence persistence
        └─> WP003 Schema resolution
              └─> WP004 SchemaName persistence
                    ├─> WP005 Lifecycle sync ──┐
                    ├─> WP007 Repository API   │
                    ├─> WP008 Review API       │
                    └─> WP009 Viewer API       │
WP001 + WP001B + WP003 + WP005 ─> WP006 History ────────┤
WP001A..WP006 ───────────────────────────────> WP010 Backfill
```

## Recommended execution order (linear, safe for one implementer)

WP001C → WP001D → WP001E → WP001F → WP001G → WP001H → WP001K → WP001J → WP001I → WP001A → WP001B → WP001 → WP002 → WP003 → WP004 → WP005 → WP006 → WP007 → WP008 → WP009 → WP010

Parallelism is possible after WP004: WP007, WP008, WP009 are independent of each other and of WP005/WP006 (WP005 guards transitions; WP007–WP009 only read persisted fields). The linear order is the default because it matches the requested sequence and keeps one task in flight.

## Index

| WP | Name | Priority | Depends on |
|---|---|---|---|
| WP001C | Schema Package Foundation (new, R2) | P0 | none |
| WP001D | Schema Definition Foundation (new, R2) | P0 | WP001C |
| WP001E | Classifier Definition Foundation (new, R2) | P0 | WP001C |
| WP001F | Mapping Definition Foundation (new, R2) | P1 | WP001C, WP001D |
| WP001G | Test Definition Foundation (new, R2) | P1 | WP001C, WP001D |
| WP001H | Documentation Foundation (new, R2) | P2 | WP001C |
| WP001K | System Template Library Foundation (new, R2) | P0 | WP001C-WP001H |
| WP001J | Import Validation Foundation (new, R2) | P1 | WP001C-WP001H |
| WP001I | Package Factory Foundation (new, R2) | P1 | WP001K (validated by WP001J) |
| WP001A | Normalized Extraction Model (new, R1) | P0 | none |
| WP001B | Classification Engine Foundation (new, R1) | P0 | WP001A, WP001E, WP001K |
| WP001 | Single Extraction Pipeline & Classification Integration | P0 | WP001A, WP001B |
| WP002 | DocumentType & Classification Confidence Persistence | P0 | WP001, WP001B |
| WP003 | Schema Resolution & Schema Match Engine | P0 | WP002, WP001K |
| WP004 | Schema Metadata Persistence | P0 | WP002, WP003 |
| WP005 | Lifecycle Synchronization | P0 | WP002, WP004 |
| WP006 | History Integration | P1 | WP001, WP001B, WP003, WP005 |
| WP007 | Repository API Exposure | P0 | WP002, WP004 |
| WP008 | Review Queue API Exposure | P0 | WP002, WP004 |
| WP009 | Viewer API Exposure | P1 | WP002, WP004 |
| WP010 | Backfill & Reconciliation | P1 | WP001A–WP006 |

## Open decisions affecting packages
D1 is superseded by R1 (no vendor detector; closed). D4 is closed (Tax Document, Identity Documents, Passport Processing). D6 (confidence threshold) WP001B; D7 (package vs global threshold) WP001E; D8 (SchemaVersion vs PackageVersion) WP001C; D9 (ERP targets, sample content) WP001K; D3 (Assigned vocabulary) WP008; D5 (Ready end state) WP005. Defaults are in `../spec.md`.

## Cross-package rules
Package assets are configuration contracts; no registry, API, persistence, mapping/test execution. The System Package Library is the single source of truth for type->schema mapping and default classifier rules. The factory and validator are never referenced from query handlers or controllers. The WP001C-K lettering is historical; the execution order above is authoritative (WP001J before WP001I because the factory output is validated by it).
No V2 services/DTOs/APIs/events. Extraction runs once per processing run; classification (Classification Engine over the Normalized Extraction Result) runs only in `BackgroundDocumentProcessor`. No vendor types outside the Infrastructure adapter. Persisted fields are the only source for type/schema. `Document.Status` is the only lifecycle source.
