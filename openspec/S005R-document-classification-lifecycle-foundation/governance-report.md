# S005R Governance Report

## ID determination
- Repository convention: `S004R` (no hyphen) in folders, file names and decision records; `S-004R` in prose. Latest approved: S-004R (WP-S004R-10 closure). Later work (S-00DS, S-00SR) uses ad-hoc IDs and is not a numbered specification, so the sequence continues at **S005R**.
- No existing S005R folder or spec. One prior mention: `S-005R / S-006R: Validation and QA, Reporting (Future)` in S-004R §17. This is a forward reference, not a spec. Recorded as decision D2; not treated as a stop condition.
- Location note: existing specs live in `openspec/specs/<name>/spec.md` and `openspec/architecture/...`; the folder `openspec/S005R-…/` follows the instruction given for this task.

## Stage 1: requirements-analyst: PASS
| Check | Finding |
|---|---|
| Capability | Classification, schema assignment, lifecycle, metadata, history, backfill, API exposure. Partly present (status enum, history catalogue, backfill pattern, DTO fields) |
| Ownership | Domain: status/metadata/transition. Application: processor, resolver, backfill. Contracts: DTO properties. API: no new controllers. Infrastructure: provider adapter only. Matches MODULE-OWNERSHIP |
| Spec ownership | Overlaps S-002R (repository) and S-004R (review) on read contracts. S005R owns type/schema/lifecycle; the other two keep their endpoints. No conflicting owner |
| Dependencies | S-002R, S-004R, audit-history, default-tenant; Syncfusion extraction only (D1 closed by R1) |
| Roadmap | Fits "document repository, processing and status tracking, extraction persistence, review workspace" delivery focus |
| Architecture impact | Additive enum member and fields; EF Core absent so schema is logical only |

## Stage 2: spec-writer: PASS
Spec contains functional requirements, acceptance criteria, dependencies, runtime, API contract, XML documentation, logical DB schema, CQRS, domain events, testing. Template sections (Purpose, Background, Requirements, Assumptions, Open Decisions, Acceptance Criteria, Traceability) present.

## Stage 3: reviewer: APPROVED (conditional on D2; D1 closed by R1)
| Area | Result |
|---|---|
| Architecture alignment | Pass; no new layers, no V2 types |
| Ownership correctness | Pass |
| CQRS | Pass; queries never classify or resolve |
| Event-driven | Pass with note: events are history entries now; payloads fixed for future publisher; no outbox change |
| EF Core standards | Pass as logical spec; migration additive/reversible |
| API standards | Pass; additive, no new routes |
| Completeness/clarity | Pass |
| Feasibility | **Risk:** `DetectDocumentType` not found in installed SmartDataExtractor 34.1.33 (grep of XML docs and DLL). Mitigated by seam + interim classifier (D1) |
| Scalability | Pass; O(1) resolve, read paths do no extra work |

## Stop conditions
| Condition | Status |
|---|---|
| Ownership conflict | None |
| Duplicate specification | None (forward reference only, D2) |
| Architecture conflict | None |
| Roadmap conflict | None |
| Feasibility concern | ~~D1~~ **Closed by R1**: classification is application-owned; no vendor detection API required |
| Governance violation | None |

## Assumption to confirm
The supplied requirement says "Review.Status: Pending/Assigned/InReview/Approved/Rejected"; code has NeedsReview/InReview/Approved/Rejected. Handled by D3.


## Architecture Refinement R1 note
Supersedes earlier statements about vendor `DetectDocumentType`, the interim classifier and the two-field metadata model. Authoritative sources: `spec.md` (FR-4A/4B/4C, FR-6A, FR-7A, §3.1-3.3), `architecture-impact-assessment.md`, `architecture-refinement-report.md`. Classification and schema resolution are application-owned; the extraction provider supplies raw extraction only; metadata is type, confidence, schema name and version.
