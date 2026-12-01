# Bold IDP — Integrations Implementation Task Format

**Document ID:** REQ-INTEGRATIONS-001-TF
**Version:** 1.0
**Status:** Draft for Review
**Applies to:** the 16 connectors and the framework delivered by `docs/work-packages/WP-012-integration-framework.md`, `docs/work-packages/WP-013-integration-connectors.md` and `docs/work-packages/WP-014-integrations-ui.md`

---

## 1. Purpose

This document defines **how an Integrations task is written, handed over and closed**, and supplies the fully decomposed task list so the work can be scheduled and implemented later without re-deriving scope.

Each task is a single pull request. A task is small enough to review in one sitting and large enough to be verifiable on its own.

---

## 2. Task Card Format

Every task is a Markdown file at:

```
.agent/tasks/<TASK-ID>.md
```

and is registered in `.agent/tasks/index.json` via `python .agent/tools/task.py add`.

> **Tooling limitation.** `task.py add` currently writes only the index entry — it does not create the Markdown task card, and the index schema (`id`, `title`, `state`, `created_at`, `depends_on`, `blocked`) has no field for a requirement reference, work package, acceptance criteria or evidence. The task card is therefore a **separate artefact** from the index entry: the card carries the full metadata, and the index carries only what the state machine needs. Two options are available and must be settled before the first task is raised — either extend the index schema and `task.py add`, or keep the card as the single source of task metadata and treat the index as a state tracker. This document assumes the latter.

### 2.1 Template

```markdown
# <TASK-ID> — <Task title>

## Summary
One sentence: what changes and for whom.

## Work Item
- Type: Feature | Bug | API Enhancement | Backend Service | Infrastructure
- Tracking ID: <ADO work item id | GitHub issue | internal id>
- Work package: WP-012 | WP-013 | WP-014
- Requirement: REQ-INTEGRATIONS-001 §<section> | openspec/specs/integrations/spec.md — <requirement line>

## Context
What exists today, and the constraint the task must respect.
2–6 bullets. Reference files, do not paste them.

## Scope
### In
- <deliverable>
### Out
- <explicit non-deliverable that a reviewer might otherwise expect>

## Implementation
1. <ordered step>
2. <ordered step>

## API Contract
| Method | Route | Permission | Purpose |
|---|---|---|---|
| ... | ... | ... | ... |

## Acceptance Criteria
- [ ] <observable, testable outcome>
- [ ] <observable, testable outcome>

## Test Plan
| Suite | Type | Coverage |
|---|---|---|
| <path> | Unit / Integration / Architecture | <what it proves> |

## Dependencies
- <other task id or work package> — <why>

## Risks
| ID | Risk | Mitigation |
|---|---|---|
| ... | ... | ... |

## Verification Commands
- `dotnet build`
- `dotnet test`
- <specific suite command>

## Evidence
| Check | Command | Result |
|---|---|---|
| Build | `dotnet build` | <actual output summary> |
| Tests | `dotnet test` | <actual pass/fail counts> |
| Architecture | `dotnet test tests/BoldIdp.ArchitectureTests` | <actual result> |

## Log
| Date | Change | Author |
|---|---|---|
| YYYY-MM-DD | Task created | <author> |
```

### 2.2 Authoring Rules

| # | Rule |
|---|---|
| TF-01 | One task maps to one branch and one pull request |
| TF-02 | Every acceptance criterion is observable by a tool — a test, a build, or a measured output. No criterion may read "works correctly" |
| TF-03 | A criterion that can only be judged by a human moves to the **Verification** section as a named review step, not into Acceptance Criteria |
| TF-04 | `NOT RUN` is recorded when a suite cannot execute (missing dependency, missing tool, unavailable target). It is never written as `PASS` |
| TF-05 | The `Out` list is mandatory. It is the primary defence against scope creep in review |
| TF-06 | A task that requires a change to the framework contracts (WP-012) states that explicitly and is escalated rather than absorbed into a connector task |
| TF-07 | Secret handling rules are restated in every task that touches credentials |
| TF-08 | The Evidence table is filled with real command output at close time — never with a prediction |

### 2.3 Branch, Commit and Pull Request Naming

Per `.agent/AGENTS.md` *Naming & PR Standard*:

| Type | Branch | Commit | Pull request title |
|---|---|---|---|
| Feature | `IDP-<ID>` | `<ID>: <summary>` | `Feature(<ID>): <short title>` |
| Backend Service | `IDP-<ID>` | `<ID>: <summary>` | `Service(<ID>): <short title>` |
| API Enhancement | `IDP-<ID>` | `<ID>: <summary>` | `API(<ID>): <short title>` |
| Infrastructure | `IDP-<ID>` | `<ID>: <summary>` | `Infra(<ID>): <short title>` |

`<ID>` is the digits-only tracking id. The harness id `T-NNN` is **not** a valid `<ID>`. If no tracking id exists, request one before creating the branch.

The pull request body follows the template referenced by `.agent/AGENTS.md` (*Naming & PR Standard*).

> **Open dependency.** `.agent/AGENTS.md` points at `.agent/pr-templates/feature.md`, but that directory does not exist in this repository — `.agent/templates/` holds the work-package, requirement, spec, ADR and decision templates instead. The template location must be confirmed (or the reference in `.agent/AGENTS.md` corrected) before the first pull request is opened. Until then, a pull request body uses the structure in §2.1.

---

## 3. Task Dependency Graph

```text
WP-012  Framework
  T-101 Job envelope + typed queue
  T-102 Storage service stream overload
  T-103 Domain model (Connection, Delivery, SyncRun, ApiClient, EnvVar)
  T-104 Permissions + authorization
  T-105 Secret store + environment variables API
  T-106 Connector contracts + catalog + health
  T-107 Integrations API surface (sources + destinations)
  T-108 API clients + token issuance
  T-109 Mobile upload links
  T-110 Source metadata on documents
        │
        ├─► T-201 Web upload connector
        ├─► T-202 Batch upload connector
        ├─► T-203 Mobile upload connector
        ├─► T-204 Shared folder connector
        ├─► T-205 Network drive connector
        ├─► T-206 SFTP connector
        ├─► T-207 Azure Blob connector
        ├─► T-208 Amazon S3 connector
        ├─► T-209 SharePoint connector
        ├─► T-210 OneDrive connector
        ├─► T-211 Google Drive connector
        ├─► T-301 REST API destination
        ├─► T-302 Webhook destination
        ├─► T-303 Database destination
        ├─► T-304 Data lake destination
        ├─► T-305 Analytics destination
        │
WP-014  UI
  T-401 Integrations page shell + tabs
  T-402 Sources tab
  T-403 Destinations tab
  T-404 API clients tab
  T-405 Environment variables tab
  T-406 Batch upload + mobile link panels
```

Every connector task (T-201 … T-305) depends on **T-106** (connector contracts) and **T-101** (job envelope). No connector task blocks another.

---

## 4. Framework Tasks (WP-012)

| ID | Title | Depends on | Acceptance highlights |
|---|---|---|---|
| T-101 | Typed integration job envelope | — | Envelope carries job type, tenant ID, payload, attempt count; FIFO and cancellation preserved; attempt increments on redelivery |
| T-102 | Stream-based document storage save | — | `IDocumentStorageService` gains a stream save; the `IFormFile` overload still passes its existing tests |
| T-103 | Integration domain model | T-101 | `IntegrationConnection`, `IntegrationDelivery`, `IntegrationSyncRun`, `ApiClient`, `EnvironmentVariable`; no vendor types in `BoldIdp.Domain` |
| T-104 | Integration permissions and authorization | — | A dedicated `IntegrationPermissions` class with its own claim type registers `Integration.Read`, `Integration.Manage`, `Integration.Test` and `Integration.Secret`; the placeholder authentication handler is extended so 401/403 can actually be produced per route |
| T-105 | Secret store and environment-variable API | T-103 | Values encrypted at rest; write-only on read; deletion blocked while referenced |
| T-106 | Connector contracts, catalog and health | T-101, T-103 | `ISourceConnector`/`IDestinationConnector`; catalog drives the UI picker; health transitions implemented |
| T-107 | Sources and destinations API surface | T-104, T-106 | Every route in WP-012 §4 exists with the `ApiResponse<T>` envelope; enable requires a prior successful test |
| T-108 | API client issuance and token endpoint | T-104, T-105 | Client-credentials and authorization-code flows; secret returned once; revocation effective |
| T-109 | Mobile upload link issuance and public upload route | T-105, T-107 | Tenant-bound, time-limited, upload-only; expiry, exhaustion and revocation all reject |
| T-110 | Source metadata on document aggregates | T-103 | `SourceKind`, `SourceConnectorId`, `SourceExternalId`, `SourceLocation`, `SourceRetrievedAtUtc` on the live entity `BoldIdp.Domain.Documents.Document`; the legacy `DocumentContext` mirrors them and retains `SourceSystem` as a compatibility projection |

---

## 5. Connector Tasks (WP-013)

Each connector task follows the same shape:

| Section | Content |
|---|---|
| Summary | One sentence |
| Work Item | Feature/Backend Service + tracking ID + WP-013 + the requirement line |
| Context | Existing framework contract used; connector-specific constraint |
| Scope — In | The adapter, its configuration schema, its test double and its integration test |
| Scope — Out | The framework (WP-012) is not modified; UI is not modified |
| Implementation | Register adapter → configuration schema → transport → idempotency cursor → health → audit → tests |
| API Contract | No new routes — the connector appears in `/integrations/sources/catalog` or `/integrations/destinations/catalog` |
| Acceptance Criteria | One line per requirement group in REQ-INTEGRATIONS-001 §5 or §6 |
| Test Plan | Unit slice + one end-to-end integration test |
| Dependencies | T-101, T-106, plus the connector's SDK task |
| Risks | Connector-specific |
| Evidence | Build, tests, architecture gate |

### 5.1 Task Register

| ID | Connector | Requirement lines | Extra dependency |
|---|---|---|---|
| T-201 | Web upload | SRC-W01…W06 | T-102 |
| T-202 | Batch upload | SRC-B01…B06 | T-201 |
| T-203 | Mobile upload | SRC-M01…M06 | T-109 |
| T-204 | Shared folder | SRC-SF01…SF05 | — |
| T-205 | Network drive | SRC-ND01…ND05 | T-204 |
| T-206 | SFTP | SRC-FT01…FT05 | — |
| T-207 | Azure Blob Storage | SRC-AB01…AB05 | — |
| T-208 | Amazon S3 | SRC-S301…S305 | — |
| T-209 | SharePoint | SRC-SP01…SP07 | — |
| T-210 | OneDrive | SRC-OD01…OD05 | T-209 |
| T-211 | Google Drive | SRC-GD01…GD06 | — |
| T-301 | REST API destination | DST-R01…R07 | T-106 |
| T-302 | Webhook destination | DST-W01…W07 | T-301 |
| T-303 | Database destination | DST-D01…D08 | T-106 |
| T-304 | Data lake destination | DST-L01…L06 | T-208, T-207 |
| T-305 | Analytics platform destination | DST-A01…A06 | T-303 |

---

## 6. UI Tasks (WP-014)

| ID | Title | Depends on | Acceptance highlights |
|---|---|---|---|
| T-401 | Integrations page shell and tabs | — | `/integrations` renders four tabs; placeholder removed; light and dark themes verified |
| T-402 | Sources tab | T-401, T-107 | Cards, status pills, test/sync/edit/enable/disable/delete, empty, loading and error states |
| T-403 | Destinations tab | T-401, T-107 | Cards, delivery counters, deliveries table, per-row retry |
| T-404 | API clients tab | T-401, T-108 | Create, list, rotate, revoke; secret shown exactly once and absent from the DOM after dismissal |
| T-405 | Environment variables tab | T-401, T-105 | Create, list, rotate, delete; masked values only; delete blocked while referenced |
| T-406 | Batch upload and mobile link panels | T-402, T-109 | Multi-file picker with per-file outcomes; link issuance with copy action and expiry |

---

## 7. Sequencing Recommendation

| Wave | Tasks | Rationale |
|---|---|---|
| Wave 1 | T-101, T-102, T-104 | Independent foundations with no dependency on the domain model |
| Wave 2 | T-103, T-105, T-106, T-110 | Domain model, secret store, connector contracts and source metadata — all depend on T-103 |
| Wave 3 | T-107, T-108, T-109 | The API surface the UI consumes |
| Wave 4 | T-201, T-202, T-203, T-301 | First vertical slice — user channels plus one destination, giving an end-to-end path |
| Wave 5 | T-401 … T-406 | The UI, in parallel with Wave 4 |
| Wave 6 | T-204 … T-211 | Storage and platform sources |
| Wave 7 | T-302 … T-305 | Remaining destinations |
| Wave 8 | Hardening | Load test, dependency vulnerability gate, security audit, connector health dashboard, reconciliation reporting |

---

## 8. Definition of Done for Every Task

- [ ] The acceptance criteria are met and each is evidenced by a passing test or a measured command output
- [ ] `dotnet build` succeeds and the result is recorded in the Evidence table
- [ ] `dotnet test` succeeds and the pass/fail counts are recorded
- [ ] `tests/BoldIdp.ArchitectureTests` passes — in particular the domain vendor ban
- [ ] The OpenAPI document regenerates and includes any new routes
- [ ] No secret appears in source, logs, responses, audit records or test fixtures
- [ ] No existing public contract changed without an explicit `api-change` classification
- [ ] The pull request body matches the confirmed pull request template (see the open dependency in §2.3)
- [ ] The branch, commit subject and pull request title match the Naming & PR Standard

---

## 9. Open Questions Affecting Task Authoring

| ID | Question | Effect on tasks | Blocking |
|---|---|---|---|
| TF-Q1 | Is EF Core the persistence target for integration state? | T-103 and T-105 may need a persistence task before them | Yes — T-103 |
| TF-Q2 | Is the production queue transport decided? | T-101 defines the seam either way; only the adapter is affected | No |
| TF-Q3 | Are shared folder and network drive one connector or two? | T-204 and T-205 share an implementation regardless | No — resolved as two IDs, one implementation |
| TF-Q4 | Which malware-scanning provider applies to connector-ingested files? | A scanning task may be needed before Wave 6 | No |
| TF-Q5 | Is the analytics adapter generic-only in the first release? | T-305 scope narrows to one reference adapter | No |
| TF-Q6 | Where is the pull request template? `.agent/AGENTS.md` points at `.agent/pr-templates/feature.md`, which does not exist | The first pull request cannot be opened until the path is confirmed or `.agent/AGENTS.md` is corrected | Yes — before the first PR |
| TF-Q7 | Should the task index schema carry the task-card metadata (requirement reference, work package, acceptance criteria, evidence)? | Determines whether `task.py add` is extended or the Markdown card remains the single source of task metadata | No — the card is the source of truth in the meantime |
| TF-Q8 | Is the persistence target for integration state EF Core with PostgreSQL? No persistence technology is named in the architecture documents | T-103 and T-105 need a repository seam either way | Yes — T-103 |
