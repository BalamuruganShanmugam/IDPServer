# S005R Readiness Assessment

| Item | State |
|---|---|
| Specification approved | Yes, conditional on D2 (D1 closed by R1) |
| Governance approved | Yes |
| Architecture approved | Yes |
| Ownership confirmed | Yes |
| Dependencies mapped | Yes |
| Lifecycle model | Approved (transition table in FR-1) |
| Classification model | Approved (closed vocabulary, once per run) |
| Schema assignment model | Approved (central resolver) |
| Metadata persistence model | Approved (logical schema §9) |
| Ready for planning | **Yes** |
| Ready for implementation | **Yes**, after D6 confirmation (D1 closed by R1) |

## Suggested plan slices (for task-planner)
1. Domain: `Archived`, transition guard, `DocumentType`/`SchemaName` on `DocumentContext`.
2. Application: schema resolver; processor integration; history `SchemaAssigned`.
3. Read paths: DTO/mapping use persisted fields; remove placeholder derivation.
4. Override command re-resolves schema.
5. Metadata backfill pass.
6. Review/viewer DTO additions and contract tests; architecture tests.

## Known risks
- D6 confidence threshold (D1 closed by R1).
- Clients matching old placeholder types (`PDFDocument`).
- `ReviewRequired → Processing` re-process path needs a defined trigger in planning.


## Architecture Refinement R1 note
Supersedes earlier statements about vendor `DetectDocumentType`, the interim classifier and the two-field metadata model. Authoritative sources: `spec.md` (FR-4A/4B/4C, FR-6A, FR-7A, §3.1-3.3), `architecture-impact-assessment.md`, `architecture-refinement-report.md`. Classification and schema resolution are application-owned; the extraction provider supplies raw extraction only; metadata is type, confidence, schema name and version.
