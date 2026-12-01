# S005R Architecture Alignment Report

| Principle / document | Alignment |
|---|---|
| ARCHITECTURE-INDEX (module map, resolve owner/spec/phase/direction) | Done; see governance-report |
| MODULE-OWNERSHIP | Domain owns status and metadata; Application owns resolver, processor, backfill; Contracts owns DTOs; API unchanged; Infrastructure only adapts the provider |
| Layering | Dependency direction unchanged; Domain gets no new references |
| CQRS-STANDARDS | Write path in processor/override; queries read persisted fields only |
| EVENT-DRIVEN-STANDARDS | Domain facts named; realised as history entries; no new bus |
| EFCORE-STANDARDS | EF Core absent; logical schema, indexes and additive migration defined |
| API-STANDARDS / API-GOVERNANCE | Additive, versioned routes untouched, XML docs required |
| Tenant isolation | Backfill and queries tenant-scoped |
| Audit | Existing history framework reused |
| No V2 / no duplicate | Enforced by architecture test |

Reuse map: `DocumentStatus` (+Archived), `DocumentContext` (+2 fields), `BackgroundDocumentProcessor`, `HistoryEventTypes` (+SchemaAssigned), `OverrideDocumentClassificationCommand`, backfill hosted-service pattern, existing DTOs.


## Architecture Refinement R1 note
Supersedes earlier statements about vendor `DetectDocumentType`, the interim classifier and the two-field metadata model. Authoritative sources: `spec.md` (FR-4A/4B/4C, FR-6A, FR-7A, §3.1-3.3), `architecture-impact-assessment.md`, `architecture-refinement-report.md`. Classification and schema resolution are application-owned; the extraction provider supplies raw extraction only; metadata is type, confidence, schema name and version.
