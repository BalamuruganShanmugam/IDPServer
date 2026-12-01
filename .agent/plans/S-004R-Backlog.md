# S-004R Enterprise Review Experience — Implementation Backlog

**Specification (source of truth):** `openspec/architecture/review-experience/S-004R-Enterprise-Review-Experience.md` (v2.0 incl. §1.5 Required Field Resolution and §4.1.1 Concurrency Control)
**Feature Decomposition:** `.agent/plans/S-004R-Feature-Decomposition.md` (F-01..F-16, WP-S004R-01..11)
**Consumer:** `.agent/workflows/execute-work-package.md` (one work package per run)
**Scope:** server-side only. No source code, no redesign, no requirement changes. "§" = specification section.

**Resolved decomposition items.** The two open items in the decomposition are now closed by the spec: required fields come from the extraction schema/template and are owned by the extraction schema service (§1.5); `rowVersion` is the canonical concurrency mechanism, `ETag` is its transport form, and no `If-Match` is required in V1 (§4.1.1). Backlog items below apply these.

**ID conventions:** Epic `EPIC-RVW-nnn` · Feature `F-nn` (from decomposition) · Story `ST-nn.m` (nn = work package) · Task `T-nn.m.k` · Work package `WP-S004R-nn`. Every task belongs to exactly one work package.

**Common Definition of Done (applies to every feature, story, task and work package unless stated otherwise):**
1. Behaviour matches the cited spec section; no endpoint, field or entity outside the spec.
2. Tests listed for the item written first (from the spec) and green; coverage of new code ≥ 80%.
3. Every query/command is tenant-scoped; cross-tenant ids return 404.
4. Existing extraction field contract and `locationMetadata` reused; no second field or bounding-box contract.
5. Build, lint/format and the harness inner gate pass (`python .agent/tools/harness.py gate run --lane inner`); a failed or un-runnable gate is recorded as NOT RUN and escalated, never skipped.
6. No secrets in source; no licensing suppression; migrations versioned and reversible.
7. Minimal diff: nothing outside the work package scope.

---

## 1. Epic Structure

| Epic | Name | Features | Work Packages | Outcome |
|------|------|----------|---------------|---------|
| EPIC-RVW-001 | Review Foundation | F-01, F-02, F-03, F-05, F-15 (conventions) | WP-S004R-01, 02, 03 | Domain model, state machine, summary, persistence, authorization, contracts and error handling in place |
| EPIC-RVW-002 | Review Intake & Workspace | F-04, F-06, F-07, F-14 | WP-S004R-04, 05, 06 | Reviews are created from extraction results and can be listed, counted and opened in the workspace |
| EPIC-RVW-003 | Review Workflow | F-08, F-09, F-10, F-11, F-12 | WP-S004R-07, 08, 09 | Lock, save draft, approve, reject, assign and reassign |
| EPIC-RVW-004 | Review Audit | F-13 | WP-S004R-10 | Immutable field-level audit written, queried and exported |
| EPIC-RVW-005 | Review Operations | F-15 (final), F-16 | WP-S004R-11 | OpenAPI 3.1, performance, security and observability targets measured |

```text
EPIC-RVW-001 ──► EPIC-RVW-002 ──► EPIC-RVW-003 ──► EPIC-RVW-004 ──► EPIC-RVW-005
```

---

## 2. Feature Backlog

Each feature: Description · Dependencies · Acceptance Criteria (AC) · Definition of Done (DoD = Common DoD + the stated extras). Detailed scope is in the decomposition; this section is the backlog record.

| Feature | Epic | Description | Dependencies | Acceptance Criteria | DoD extras |
|---------|------|-------------|--------------|---------------------|-----------|
| **F-01 Review Foundation** | 001 | Review aggregate, `ReviewStatus` (NeedsReview, InReview, Approved, Rejected), field `ValidationStatus` (Validated, NeedsReview, Missing, Modified), `ReviewReason`, state machine (§6), invariants (§3.1), domain events (§3.2) | Extraction field contract (S-002R) | Only the §6.3 transitions exist; approve/reject from `NeedsReview` rejected; terminal states immutable; `ApprovedData` non-null iff Approved; `OverallConfidence` in [0,1]; each behaviour raises its event | Unit tests for every transition and invariant |
| **F-02 Review Summary Calculation** | 001 | Summary metrics and overall confidence (§5, 5.1, 5.2) on the effective (draft-overlaid) field set | F-01 | Counts sum to `totalFields`; `issueCount = needsReviewFields + missingFields`; Modified never an issue; revert restores prior status; confirm makes Validated; issueCount 0 when Approved | Table-driven unit tests incl. empty and rounding cases |
| **F-03 Review Persistence Foundation** | 001 | Phase 1 (in-memory first, S-003A pattern): `IReviewRepository`, `IReviewLockRepository`, `IReviewAuditRepository` contracts and thread-safe in-memory implementations for Review, ReviewField, ReviewReason, ReviewLock, ReviewAudit responsibilities (§11). Phase 2 (EF Core/PostgreSQL) is WP-S004R-02R | F-01 | Tenant-scoped access on every repository call; ReviewField mirrors extraction contract; one active lock per review; ReviewAudit append-only (no update/delete); application depends only on contracts | Repository unit tests; concurrency tests; contracts replaceable without Domain/Application change |
| **F-05 Authorization & Tenant Isolation** | 001 | Permissions `Review.Read`, `Review.Work`, `Review.Assign`, `Review.Manage`, `Review.ForceUnlock`, `Review.Audit.Read` (§10); tenant from token | Platform AuthN/AuthZ | Each endpoint enforces its permission; cross-tenant → 404; checks run before aggregate load; Reviewer-role check for assignment targets | Authorization matrix test passes |
| **F-15 API Contracts, Errors & OpenAPI** | 001 (conventions) / 005 (final) | DTOs, ProblemDetails for 400/401/403/404/409/422/423/500, validation constraints, operationIds, shared components (§2.11). 409 `state-conflict` covers invalid transitions **and** `rowVersion` mismatch | F-06..F-14 (applied) | Every documented error status reproducible; unknown POST properties rejected; generated OpenAPI 3.1 validates | OpenAPI document produced in WP-11 |
| **F-04 Review Creation** | 002 | Internal creation on extraction-completed (§1.4 rules 1–3, §1.5 required-field reason) | F-01, F-02, F-03; extraction-completed event; extraction schema service | No reason → no review; primary reason by precedence; `ManualReviewRequired` primary only if sole; unresolved required field adds `MissingRequiredField` and field `Missing`; duplicate event → no second active review; initial summary computed | Event contract confirmed before start |
| **F-06 Review Queue** | 002 | `GET /reviews` (§2.1, §7) | F-03, F-04, F-05 | Four views by status; filters/sort/paging per spec; derived priority; only the six core fields (+ optional assignee/lockedBy); no repository or processing fields | Query P95 < 500 ms on seeded volume |
| **F-07 Review Workspace** | 002 | `GET /reviews/{id}/workspace` (§2.2) | F-02, F-03, F-05 | Fields in extraction structure with `locationMetadata`; draft overlay (`Modified`, source `Reviewer`); `ETag` = rowVersion; read-only | 500 fields ≤ 1 s |
| **F-14 Review Statistics** | 002 | `GET /reviews/stats` (§2.9) | F-03, F-05 | byStatus, byReason, averageReviewDurationSeconds, oldestNeedsReviewAt; tenant-scoped; counts equal queue totals | – |
| **F-08 Review Locking** | 003 | `POST /lock`, `/unlock` (§2.4, §4, §4.1.1) | F-01, F-03, F-05, F-13 hook | Atomic acquisition; owner renew; 423 with `lockedBy`/`expiresAt`; expiry at read time; force unlock audited; unlock idempotent 204 and never changes status or discards draft; lock on `NeedsReview` starts review; terminal → 409 | Concurrency tests |
| **F-09 Review Drafts** | 003 | `POST /draft` (§2.3) | F-01, F-02, F-08 | Lock required (423); stale rowVersion → 409; unknown fieldId → 422; terminal → 409; partial updates; revert; notes ≤ 2000; idempotent per `correlationId`; implicit start; original data untouched | Concurrency + idempotency tests |
| **F-10 Review Approval** | 003 | `POST /approve` (§2.5, §1.5) | F-08, F-09 | Only from `InReview`; lock owned; unresolved required field or any `NeedsReview`/`Missing` field → 422 with per-field errors; `ApprovedData` stored; lock released; `ReviewApproved` published | – |
| **F-11 Review Rejection** | 003 | `POST /reject` (§2.6) | F-08 | Only from `InReview`; `reason` ≤ 100 and `notes` ≤ 2000 required; draft retained; lock released; `ReviewRejected` carries `requiresReExtraction`; response does not wait for re-extraction | – |
| **F-12 Review Assignment** | 003 | `POST /assign`, `/reassign` (§2.7) | F-01, F-05, F-08 | Assign only if unassigned, reassign only if assigned; no status change; locked reassign needs `Review.Manage` and force-releases lock keeping the draft; target must be tenant Reviewer (422); terminal → 409; rowVersion enforced | – |
| **F-13 Review Audit** | 004 | Audit writer (10 events), field-level changes, `GET /audit`, export (§8) | F-01, F-03; emission points in F-04, F-08–F-12 | 100% of state-changing actions audited in the same transaction; before/after per attribute; one `FieldModified` per changed field; no update/delete; replay reconstructs a field's history; HMAC integrity; retention configurable | Audit tests per event |
| **F-16 Hardening & NFRs** | 005 | §12 phase 4, §13 targets | All | P95 < 500 ms, P99 < 1000 ms at 1000+ concurrent users; no critical/high findings; coverage > 80%; error rate < 0.1% | Measured results recorded as evidence |

---

## 3. Story Backlog

| Story | Title | Feature | Description | Dependencies | Acceptance Criteria |
|-------|-------|---------|-------------|--------------|---------------------|
| ST-01.1 | Create Review Aggregate | F-01 | Review aggregate root with the §3.1 attributes (ReviewStatus, ReviewReason, Reasons, IssueCount, OverallConfidence, OriginalFields, DraftData, ApprovedData, assignment, lock, timeline, RowVersion) reusing the extraction field type | – | Aggregate constructible only in `NeedsReview`; no `Pending`/`InProgress`/`Escalated`; no ReviewWorkspace aggregate |
| ST-01.2 | Implement Review State Machine | F-01 | Behaviours Start, AcquireLock, ReleaseLock, SaveDraft, Approve, Reject, Assign, Reassign with §6.3 rules | ST-01.1 | Valid transitions succeed; invalid raise a conflict outcome mapped later to 409; terminal immutable; draft/approve/reject require unexpired lock owned by caller |
| ST-01.3 | Define Domain Events | F-01 | The ten events of §3.2 with payload needed by audit | ST-01.2 | Each behaviour raises its event(s); `FieldModified` per changed field |
| ST-01.4 | Implement Review Summary Calculator | F-02 | Metrics and confidence rules of §5 | ST-01.1 | All AC of F-02 |
| ST-01R.1 | Complete Audit-Relevant Event Payloads | F-01, F-13 (input) | Extend ReviewCreated, ReviewApproved, ReviewRejected, ReviewDraftSaved, FieldModified, ReviewLocked and ReviewUnlocked payloads with the data §8.2/§8.3 require | ST-01.3 | Every payload field named in the WP-S004R-01R scope is present and populated; no event carries data outside §8 |
| ST-01R.2 | Complete Audit Event Emission | F-01, F-13 (input) | Raise `ReviewAssigned` on implicit assignment in `Start()`; raise `ReviewUnlocked` (`expired=true`) when an expired lock is cleaned up | ST-01R.1 | Every state or assignment/lock change raises an event; no silent state change remains |
| ST-01R.3 | Immutable Review Snapshots | F-01 | Callers cannot mutate `OriginalFields`, `ApprovedData.Fields` or draft snapshots | ST-01.2 | Mutating a returned or supplied field object never changes aggregate state |
| ST-01R.4 | Remediation Test Suite | F-01, F-02 | Event payload, lock renewal, lock expiration, confidence range, snapshot immutability and audit completeness tests | ST-01R.1–01R.3 | All listed test categories present and green |
| ST-02.1 | Review Repository Contract and In-Memory Store | F-03 | `IReviewRepository` (save, get, update, delete, exists, list) and `InMemoryReviewRepository` (`ConcurrentDictionary<Guid, Review>`), tenant-scoped, rowVersion conflict detection in memory, reasons stored with the Review | ST-01.1 | Round-trips all aggregate attributes incl. reasons; cross-tenant get returns nothing; stale version update fails |
| ST-02.2 | ReviewField Persistence via Review Repository | F-03 | Original snapshot, draft, approved values stored with the Review aggregate; reuses extraction field type | ST-02.1 | Mirrors extraction contract; no second field model; `locationMetadata` is the only region |
| ST-02.3 | Review Lock Repository Contract and In-Memory Store | F-03 | `IReviewLockRepository` (acquire, renew, release, get active, check status) and `InMemoryReviewLockRepository` (`ConcurrentDictionary<Guid, ReviewLock>`); expiry evaluated on read; process-local (documented limitation) | ST-02.1 | One active lock per review; parallel acquire → one winner; expiry and ownership validated |
| ST-02.4 | Review Audit Repository Contract and In-Memory Store | F-03 | `IReviewAuditRepository` (persist, history, query) and `InMemoryReviewAuditRepository` (`ConcurrentDictionary<Guid, ReviewAudit>`); append-only with field-level changes | ST-02.1 | No update/delete operation exposed; history retrievable in order |
| ST-02.5 | In-Memory Registration and Migration Readiness | F-03 | DI registration of the three in-memory repositories; contracts free of storage types; documentation of Phase 2 path | ST-02.1–02.4 | Application depends only on contracts; no EF Core/PostgreSQL reference |
| ST-03.1 | Implement Permission Policies and Tenant Guard | F-05 | Policies for the six permissions; tenant resolved from token; role check for assignment targets | – | AC of F-05 |
| ST-03.2 | Create Shared Contract DTOs | F-15 | `LocationMetadata`, reused `ExtractionField`, `ReviewSummary`, `ValidationError`, string enums, base64 `rowVersion` | ST-01.1 | Single definition each; enums serialize by name |
| ST-03.3 | Implement ProblemDetails Mapping | F-15 | 400/401/403/404/409/422/423/500 mapping with `correlationId`, `errors[]`, extensions (`lockedBy`, `expiresAt`, `currentStatus`); 409 for invalid transitions and rowVersion mismatch | ST-01.2 | Each status reproducible; no internal detail leaked |
| ST-03.4 | Implement Request Validation Conventions | F-15 | Constraints of §2.11 (paging, lengths, ranges, ≤ 500 modifiedFields, unique fieldId, unknown property rejection) and `correlationId` handling | ST-03.2 | Violations → 400; business violations → 422 |
| ST-04.1 | Create Review from Extraction Completed | F-04 | Subscriber + `CreateReviewCommand` snapshotting original fields | WP-02 | Review created in `NeedsReview` with summary and `IssueCount`/`OverallConfidence` |
| ST-04.2 | Implement Review Reason Evaluation | F-04 | Reasons per §1.4 triggers, tenant thresholds, precedence, sole-ManualReviewRequired rule | ST-04.1 | AC of F-04 |
| ST-04.3 | Apply Required Field Resolution | F-04 | Consume required/optional designation from the extraction schema service (not defined in review module); unresolved → field `Missing` + `MissingRequiredField` | ST-04.2 | Null, empty, or `Missing` value on a required field = unresolved; optional fields never add the reason |
| ST-04.4 | Prevent Duplicate Active Reviews | F-04 | One active review per extraction result; re-extraction after rejection creates a new review | ST-04.1 | Duplicate event is a no-op |
| ST-05.1 | Create Review Queue Query | F-06 | GetReviewQueueQuery with filters, sort, paging | WP-02, WP-03 | AC of F-06 |
| ST-05.2 | Implement Derived Priority Ordering | F-06 | Reason weight → issueCount desc → createdAt asc for `sortBy=priority` | ST-05.1 | Order verified with mixed data |
| ST-05.3 | Create Queue Response Mapping | F-06 | Queue DTO limited to approved fields | ST-05.1 | No repository/processing/extracted-value fields |
| ST-05.4 | Create Review Stats Query | F-14 | GetReviewStatsQuery | ST-02.5 | AC of F-14 |
| ST-06.1 | Create Workspace Query | F-07 | GetReviewWorkspaceQuery returning review, summary, viewer, fields | WP-02 | Single call; read-only |
| ST-06.2 | Create Workspace Response Mapping | F-07 | Extraction field structure with draft overlay, lock info (`isOwnedByCaller`), viewer block, `ETag` = rowVersion | ST-06.1 | `Modified` + source `Reviewer` for changed fields; `locationMetadata` exact shape |
| ST-07.1 | Create Review Lock Service | F-08 | Atomic acquire/renew with expiry (default 15 min, tenant 5–60) | WP-02 | One winner on race; owner renew; 423 data |
| ST-07.2 | Create Acquire Lock Command and Endpoint | F-08 | `POST /lock`, implicit start of `NeedsReview` | ST-07.1 | Emits `ReviewLocked` (+ `ReviewStarted` when starting) |
| ST-07.3 | Create Release Lock Command and Endpoint | F-08 | `POST /unlock`, idempotent, force unlock | ST-07.1 | 204; status and draft unchanged; forced flagged |
| ST-07.4 | Implement Concurrency Control | F-08 | rowVersion validation shared by all mutating handlers (§4.1.1), ETag exposure | ST-02.5 | Mismatch → 409 `state-conflict` |
| ST-08.1 | Create Save Draft Command | F-09 | `POST /draft` | ST-07.2, ST-07.4 | AC of F-09 |
| ST-08.2 | Create Approve Review Command | F-10 | `POST /approve` including §1.5 required-field evaluation | ST-08.1 | AC of F-10 |
| ST-08.3 | Create Reject Review Command | F-11 | `POST /reject` | ST-07.2 | AC of F-11 |
| ST-08.4 | Publish Approved and Rejected Events | F-10/F-11 | Downstream publication via job queue; re-extraction follow-up asynchronous | ST-08.2, ST-08.3 | Event carries `requiresReExtraction`; HTTP not blocked |
| ST-09.1 | Create Assign Review Command | F-12 | `POST /assign` | WP-07 | AC of F-12 |
| ST-09.2 | Create Reassign Review Command | F-12 | `POST /reassign` incl. forced lock release | ST-09.1 | AC of F-12 |
| ST-10.1 | Create Audit Writer | F-13 | Same-transaction entries for all ten events | WP-02 | 100% of state changes recorded |
| ST-10.2 | Implement Field-Level Change Tracking | F-13 | `fieldChanges[]` with before/after value, validationStatus, locationMetadata; revert recorded | ST-10.1 | Replay reconstructs history |
| ST-10.3 | Create Audit Trail Query | F-13 | GetReviewAuditQuery, paged, filters `eventType`, `fieldId`, ascending | ST-10.1 | Requires `Review.Audit.Read` |
| ST-10.4 | Implement Audit Integrity, Retention and Export | F-13 | HMAC (key externalized), 7-year retention config, CSV/JSON export | ST-10.1 | Tamper detectable; export honours filters and permission |
| ST-11.1 | Generate OpenAPI 3.1 Document | F-15 | Operations, schemas, errors per §2.11 | WP-05–10 | Validates; no manual redesign |
| ST-11.2 | Performance and Index Tuning | F-16 | Load tests and index tuning | WP-05–10 | Targets measured |
| ST-11.3 | Security Review and Dependency Scan | F-16 | Authorization/tenant review, dependency scan | WP-05–10 | No critical/high findings |
| ST-11.4 | Observability | F-16 | Structured logs, metrics, health checks | WP-05–10 | Liveness/readiness defined; no audit suppression |

---

## 4. Task Backlog

Each task is small, independent within its package order, and verifiable. "V:" = verification. Tests are written before or with the task they verify (test-first).

### WP-S004R-01 — Domain Foundation
| Task | Title | Story | V |
|------|-------|-------|---|
| T-01.0 | Confirm extraction field contract exposes stable `fieldId` + the 8 properties; escalate if not | ST-01.1 | Written confirmation in evidence |
| T-01.1.1 | Create ReviewStatus enum (NeedsReview, InReview, Approved, Rejected) | ST-01.1 | Exactly four values |
| T-01.1.2 | Create FieldValidationStatus enum (Validated, NeedsReview, Missing, Modified) | ST-01.1 | Exactly four values |
| T-01.1.3 | Create ReviewReason enum (five reasons) | ST-01.1 | Exactly five values |
| T-01.1.4 | Create value objects: FieldChange, ReviewDraftData, ReviewApprovedData, LocationMetadata reuse | ST-01.1 | No second bounding model |
| T-01.1.5 | Create Review aggregate root with attributes and invariants | ST-01.1 | Invariant tests |
| T-01.2.1 | Write transition tests (all valid and invalid per §6.3) | ST-01.2 | Tests red then green |
| T-01.2.2 | Implement Start / AcquireLock / ReleaseLock behaviours | ST-01.2 | Tests |
| T-01.2.3 | Implement SaveDraft / Approve / Reject behaviours (lock-ownership precondition) | ST-01.2 | Tests |
| T-01.2.4 | Implement Assign / Reassign behaviours | ST-01.2 | Tests |
| T-01.3.1 | Define the ten domain events with audit payload | ST-01.3 | Each behaviour raises expected events |
| T-01.4.1 | Write summary calculator tests (counts, issueCount, confidence rules, rounding, empty) | ST-01.4 | Red then green |
| T-01.4.2 | Implement summary calculator | ST-01.4 | Tests |

### WP-S004R-01R — Review Foundation Remediation
Applies to the code delivered by WP-S004R-01 (`BoldIdp.Domain/Reviews`). Domain layer only: no persistence, API or handler work. Tests are written first (red), then the change (green).

| Task | Title | Story | V |
|------|-------|-------|---|
| T-01R.1.1 | Write event payload tests for all seven extended events (red) | ST-01R.1 | Tests fail for missing members |
| T-01R.1.2 | ReviewCreated: add initial summary (ReviewSummary) | ST-01R.1 | Payload equals `GetSummary()` at creation |
| T-01R.1.3 | ReviewApproved: add final summary and approval notes | ST-01R.1 | Payload equals approved summary and notes |
| T-01R.1.4 | ReviewRejected: add rejection notes | ST-01R.1 | Payload carries notes |
| T-01R.1.5 | ReviewDraftSaved: add notes before, notes after and updated summary | ST-01R.1 | Before is the previous draft note, after the new one |
| T-01R.1.6 | FieldModified: add LocationMetadata before and after | ST-01R.1 | Values reflect effective state before and after the change |
| T-01R.1.7 | ReviewLocked: add `Renewed` flag | ST-01R.1 | False on first acquisition, true on owner renewal |
| T-01R.1.8 | ReviewUnlocked: add `Expired` flag | ST-01R.1 | False for release by owner or force; true for expired cleanup |
| T-01R.2.1 | Write audit completeness tests (red): implicit assignment, expired cleanup, every transition | ST-01R.2 | Tests fail before change |
| T-01R.2.2 | Raise ReviewAssigned in Start() when assigning the caller | ST-01R.2 | One ReviewAssigned, ordered before ReviewStarted; none when already assigned |
| T-01R.2.3 | Raise ReviewUnlocked with `Expired=true` when an expired lock is cleaned up (ReleaseLock and re-acquisition by another user) | ST-01R.2 | One event per cleanup; none when no lock exists |
| T-01R.2.4 | Review the full behaviour-to-event table and confirm no transition lacks an event | ST-01R.2 | Table recorded in evidence |
| T-01R.3.1 | Write immutability tests (red): mutate returned OriginalFields, ApprovedData.Fields, field objects supplied to Create, draft changes | ST-01R.3 | Tests fail before change |
| T-01R.3.2 | Return defensive copies (or read-only projections) for OriginalFields and ApprovedData.Fields | ST-01R.3 | Tests green |
| T-01R.3.3 | Copy field objects supplied to Create and to ApprovedData at construction; make draft snapshot read-only | ST-01R.3 | Tests green |
| T-01R.4.1 | Lock renewal tests (owner renew, expiry extended, AcquiredAt kept, Renewed flag) | ST-01R.4 | Green |
| T-01R.4.2 | Lock expiration tests (expired lock treated as absent, another user may acquire, previous owner's write rejected, cleanup event) | ST-01R.4 | Green |
| T-01R.4.3 | Confidence range tests (all values within [0,1] for valid input; define and test the behaviour for out-of-range input as recorded in evidence) | ST-01R.4 | Green |
| T-01R.4.4 | Legacy validation status mapping test (e.g. unknown value treated as NeedsReview) | ST-01R.4 | Green |
| T-01R.4.5 | Re-run the full unit suite and architecture tests; record results | ST-01R.4 | No regressions |

### WP-S004R-02 — Review Persistence Foundation (in-memory first)
| Task | Title | Story | V |
|------|-------|-------|---|
| T-02.1.1 | Create `IReviewRepository` contract (save, get, update, delete, exists, list; tenant-scoped; async) | ST-02.1 | Contract compiles without storage types |
| T-02.1.2 | Create `InMemoryReviewRepository` on `ConcurrentDictionary<Guid, Review>` with rowVersion conflict detection | ST-02.1 | Round trip, stale version fails |
| T-02.2.1 | Verify original/draft/approved field data and reasons round-trip through the repository (no second field model) | ST-02.2 | Round-trip test |
| T-02.3.1 | Create `IReviewLockRepository` contract (acquire, renew, release, get active, check status) | ST-02.3 | Contract test |
| T-02.3.2 | Create `InMemoryReviewLockRepository` with atomic acquire, owner renew, release, expiry on read | ST-02.3 | Parallel test: one winner; expiry test |
| T-02.4.1 | Create `ReviewAudit` record, `IReviewAuditRepository` contract and `InMemoryReviewAuditRepository`; append-only | ST-02.4 | No update/delete API; history test |
| T-02.5.1 | Enforce tenant scoping on every repository call | ST-02.5 | Cross-tenant test |
| T-02.5.2 | Register in-memory repositories in DI; document process-local lock limitation and Phase 2 path | ST-02.5 | Registration test |
| T-02.5.3 | Create `ReviewRepositoryTests`, `ReviewLockRepositoryTests`, `ReviewAuditRepositoryTests` (incl. concurrent access) | ST-02.5 | Green |

**Not in WP-S004R-02:** EF Core, PostgreSQL, Npgsql, DbContext, entity configurations, migrations, database RowVersion columns, lock tables, relational constraints, queue indexes. These move to WP-S004R-02R.

### WP-S004R-02R — Review Persistence Migration to EF Core/PostgreSQL (Post-MVP)
| Task | Title | Story | V |
|------|-------|-------|---|
| T-02R.1 | Create ReviewDbContext, entity configurations (Review, ReviewReason, ReviewField, ReviewLock unique per review, ReviewAudit), TenantId query filter | ST-02R.1 | Mapping tests |
| T-02R.2 | EF Core repositories implementing the unchanged Phase 1 contracts; optimistic concurrency token (xmin) | ST-02R.1 | Stale RowVersion fails |
| T-02R.3 | Lock table persistence with atomic conditional acquisition; audit tables append-only | ST-02R.1 | Parallel lock test: one winner |
| T-02R.4 | Queue indexes (tenant, status, reason, assignee, updatedAt, issueCount) and reversible migration scripts | ST-02R.1 | Index presence; up/down run |
| T-02R.5 | PostgreSQL integration tests with Testcontainers | ST-02R.1 | Green |

Acceptance criteria: persistence migrated to EF Core; PostgreSQL provider configured; repository contracts, application services and domain model unchanged; optimistic concurrency, lock and audit persistence implemented; migrations implemented; PostgreSQL integration tests pass; backward compatible; zero application-layer modifications. Resolves D-S004R-02-01 (decision made at start of this package).

### WP-S004R-03 — Authorization, Contracts, Errors
| Task | Title | Story | V |
|------|-------|-------|---|
| T-03.1.1 | Define permission constants and policies (six permissions) | ST-03.1 | Policy registry test |
| T-03.1.2 | Create tenant guard and Reviewer-role lookup abstraction | ST-03.1 | Tests |
| T-03.1.3 | Create authorization matrix test (endpoint × permission) | ST-03.1 | Green |
| T-03.2.1 | Create ReviewSummary, ValidationError, ProblemDetails extension DTOs | ST-03.2 | Schema test |
| T-03.2.2 | Reuse ExtractionField/LocationMetadata in review DTOs; enum serialization by name | ST-03.2 | Serialization test |
| T-03.3.1 | Create exception/result-to-ProblemDetails mapping for 400/401/403/404/409/422/423/500 | ST-03.3 | One test per status |
| T-03.3.2 | Map invalid transitions and rowVersion mismatch to 409 `state-conflict` | ST-03.3 | Two tests |
| T-03.4.1 | Create request validators per §2.11 constraints | ST-03.4 | Boundary tests |
| T-03.4.2 | Reject unknown properties on POST bodies; handle `correlationId` | ST-03.4 | Tests |

### WP-S004R-04 — Review Creation
| Task | Title | Story | V |
|------|-------|-------|---|
| T-04.0 | RESOLVED architecture dependency: event contract, threshold source and schema-service interface fixed by decisions D1-D5 (spec 1.6-1.10). Status: Completed | ST-04.1 | Spec 1.6-1.10; `.agent/plans/S-004R-WP04-Decision-Record.md` |
| T-04.1.0 | Define `ExtractionCompletedEvent`, `IExtractionSchemaService`, `ITenantReviewConfigurationProvider` contracts per spec 1.6-1.8 | ST-04.1 | Compile; contract tests |
| T-04.1.1 | Create CreateReviewCommand and handler | ST-04.1 | Tests |
| T-04.1.2 | Create extraction-completed event subscriber | ST-04.1 | Integration test |
| T-04.2.1 | Create reason evaluator with precedence | ST-04.2 | Precedence matrix tests |
| T-04.2.2 | Implement "no reason → no review" and sole-ManualReviewRequired rule | ST-04.2 | Tests |
| T-04.3.1 | Create required-field resolver adapter over the extraction schema service | ST-04.3 | Null/empty/Missing tests; optional ignored |
| T-04.3.2 | Set field `Missing` and add `MissingRequiredField` at creation | ST-04.3 | Tests |
| T-04.4.1 | Create duplicate-active-review guard | ST-04.4 | Duplicate event test; re-extraction test |
| T-04.4.2 | Emit ReviewCreated event | ST-04.1 | Event test |

### WP-S004R-05 — Queue & Stats
| Task | Title | Story | V |
|------|-------|-------|---|
| T-05.1.1 | Create GetReviewQueueQuery and DTO (queue item fields only) | ST-05.1/05.3 | Contract test |
| T-05.1.2 | Create GetReviewQueueQuery handler: filters (status[], reason[], assignedTo incl. `me`, search, updated range) | ST-05.1 | Filter tests |
| T-05.1.3 | Implement sorting and paging validation (pageSize 1–100); default order createdAt desc → priority → reviewId asc (D-S004R-05-Ordering-001); FluentValidation validator | ST-05.1 | 400 tests |
| T-05.2.1 | Implement derived priority ordering | ST-05.2 | Order test |
| T-05.3.1 | Create GET /reviews endpoint with `Review.Read` | ST-05.1 | Authorization test |
| T-05.3.2 | Add negative contract test: no repository/processing/extracted-value fields | ST-05.3 | Green |
| T-05.4.1 | Create GetReviewStatsQuery, handler, DTO | ST-05.4 | Tests |
| T-05.4.2 | Create GET /reviews/stats endpoint; test counts equal queue totals | ST-05.4 | Green |

### WP-S004R-06 — Workspace
| Task | Title | Story | V |
|------|-------|-------|---|
| T-06.1.1 | Create GetReviewWorkspaceQuery and DTO | ST-06.1 | Contract test |
| T-06.1.2 | Create handler loading review + fields (tenant-scoped) | ST-06.1 | 404 other tenant |
| T-06.2.1 | Implement draft overlay mapping (`Modified`, source `Reviewer`) | ST-06.2 | Resume test |
| T-06.2.2 | Compute summary via calculator; viewer block; lock info with `isOwnedByCaller` | ST-06.2 | Tests |
| T-06.2.3 | Expose `ETag` equal to `rowVersion` | ST-06.2 | Header test |
| T-06.3.1 | Create GET /reviews/{id}/workspace endpoint | ST-06.1 | Authorization test |
| T-06.3.2 | Add no-side-effect test and 500-field timing test (≤ 1 s) | ST-06.1 | Green |

### WP-S004R-07 — Locking
| Task | Title | Story | V |
|------|-------|-------|---|
| T-07.1.1 | Create lock service (acquire, renew, expiry at read time, configurable duration) | ST-07.1 | Unit tests |
| T-07.2.1 | Create AcquireReviewLockCommand and handler (implicit start) | ST-07.2 | Tests |
| T-07.2.2 | Create POST /lock endpoint and ReviewLockResponse | ST-07.2 | Contract test |
| T-07.2.3 | Map held-by-other to 423 with `lockedBy`/`expiresAt`; terminal to 409 | ST-07.2 | Tests |
| T-07.3.1 | Create ReleaseReviewLockCommand and handler (idempotent, owner or `Review.ForceUnlock`) | ST-07.3 | Tests |
| T-07.3.2 | Create POST /unlock endpoint (204) | ST-07.3 | Contract test |
| T-07.4.1 | Create shared rowVersion check used by mutating handlers | ST-07.4 | Mismatch → 409 |
| T-07.4.2 | Write concurrency tests: parallel acquire, expiry takeover, previous owner write → 423, resume from draft | ST-07.1 | Green |

### WP-S004R-08 — Draft, Approve, Reject
| Task | Title | Story | V |
|------|-------|-------|---|
| T-08.1.1 | Create SaveReviewDraftCommand, request/response DTOs, validator | ST-08.1 | Boundary tests |
| T-08.1.2 | Create handler: apply partial changes, revert-to-original, notes replace, idempotent by `correlationId` | ST-08.1 | Tests |
| T-08.1.3 | Implicit start and lock-expiry extension | ST-08.1 | Tests |
| T-08.1.4 | Create POST /draft endpoint; error matrix tests (409, 422, 423) | ST-08.1 | Green |
| T-08.2.1 | Create ApproveReviewCommand, DTOs, validator | ST-08.2 | Tests |
| T-08.2.2 | Evaluate effective field set against required fields (§1.5) and unresolved statuses → 422 with per-field errors | ST-08.2 | Tests |
| T-08.2.3 | Store ApprovedData; apply approval confidence rule; release lock | ST-08.2 | Tests |
| T-08.2.4 | Create POST /approve endpoint; NeedsReview → 409 test | ST-08.2 | Green |
| T-08.3.1 | Create RejectReviewCommand, DTOs, validator (reason ≤ 100, notes ≤ 2000) | ST-08.3 | Tests |
| T-08.3.2 | Create handler: retain draft, release lock, terminal state | ST-08.3 | Tests |
| T-08.3.3 | Create POST /reject endpoint | ST-08.3 | Contract test |
| T-08.4.1 | Publish ReviewApproved / ReviewRejected (with `requiresReExtraction`) via job queue | ST-08.4 | Event tests |
| T-08.4.2 | Add authorization tests for the three endpoints | ST-08.1–08.3 | Green |
| T-08.5.1 | rowVersion regression tests: value changes on save draft, update draft, approve, reject, lock renew, lock release (D-S004R-07-01 §1) | ST-07.4 | Green |
| T-08.5.2 | Implement event drain at the repository/handler save boundary: extract, write audit, clear (D-S004R-07-02) | ST-08.1–08.3 | Events never processed twice |
| T-08.5.3 | Domain event audit verification: draft, approve, reject events recorded once with tenant and actor | ST-08.1–08.3 | Audit tests |
| T-08.5.4 | Audit persistence validation (failed audit write does not clear events) and approval/draft event validation | ST-08.1–08.3 | Tests |
| T-08.5.5 | Wire `ReviewConcurrencyGuard.EnsureRowVersion` into draft, approve, reject handlers | ST-07.4 | Mismatch → 409 |

### WP-S004R-09 — Assignment
| Task | Title | Story | V |
|------|-------|-------|---|
| T-09.1.1 | Create AssignReviewCommand, DTOs, validator (incl. rowVersion) | ST-09.1 | Tests |
| T-09.1.2 | Create handler: unassigned-only, state rules, Reviewer role/tenant check (422) | ST-09.1 | Tests |
| T-09.1.3 | Create POST /assign endpoint (`Review.Assign`) | ST-09.1 | Authorization test |
| T-09.2.1 | Create ReassignReviewCommand, DTOs, validator | ST-09.2 | Tests |
| T-09.2.2 | Create handler: assigned-only; locked review requires `Review.Manage`, force-release lock, keep draft | ST-09.2 | Tests |
| T-09.2.3 | Create POST /reassign endpoint; terminal → 409 test | ST-09.2 | Green |

### WP-S004R-10 — Audit
| Task | Title | Story | V |
|------|-------|-------|---|
| T-10.1.1 | Create audit entry model and writer (same transaction) | ST-10.1 | Transaction test |
| T-10.1.2 | Create handlers for ReviewCreated, ReviewAssigned, ReviewReassigned, ReviewStarted | ST-10.1 | One test per event |
| T-10.1.3 | Create handlers for ReviewLocked, ReviewUnlocked (incl. `forced`), ReviewDraftSaved, ReviewApproved, ReviewRejected | ST-10.1 | One test per event |
| T-10.2.1 | Create field-diff and FieldModified handler (one per changed field, shared `correlationId`) | ST-10.2 | Tests |
| T-10.2.2 | Record reverts; write replay test reconstructing a field's history | ST-10.2 | Green |
| T-10.3.1 | Create GetReviewAuditQuery, handler, DTO | ST-10.3 | Tests |
| T-10.3.2 | Create GET /audit endpoint (`Review.Audit.Read`; filters; ascending) | ST-10.3 | Authorization test |
| T-10.4.1 | Implement HMAC integrity with externalized key; verification test | ST-10.4 | Tamper test |
| T-10.4.2 | Implement retention configuration (7 years) | ST-10.4 | Config test |
| T-10.4.3 | Implement CSV/JSON export honouring filters and permission | ST-10.4 | Tests |
| T-10.5.1 | End-to-end audit coverage test across WP 04, 07, 08, 09 | ST-10.1 | 100% of actions |

### WP-S004R-11 — OpenAPI & Hardening
| Task | Title | Story | V |
|------|-------|-------|---|
| T-11.1.1 | Generate OpenAPI 3.1 with operationIds = command/query names, shared components | ST-11.1 | Validator passes |
| T-11.1.2 | Verify removed endpoints absent | ST-11.1 | Test |
| T-11.2.1 | Load test queue and workspace (P95 < 500 ms, P99 < 1000 ms, 1000+ users) | ST-11.2 | Measured report |
| T-11.2.2 | Tune indexes from measurements | ST-11.2 | Re-measure |
| T-11.3.1 | Run security review (tenant isolation, authorization) and dependency scan | ST-11.3 | No critical/high |
| T-11.4.1 | Add structured logging, metrics, liveness/readiness | ST-11.4 | Health test |
| T-11.4.2 | Record coverage (> 80%) and error-rate evidence | ST-11.4 | Report |

---

## 5. Work Package Breakdown

| WP | Name | Features | Stories | Tasks | Depends on | Effort | Risk |
|----|------|----------|---------|-------|-----------|--------|------|
| WP-S004R-01 | Review Domain Foundation | F-01, F-02 | ST-01.1–01.4 | T-01.* | – | 5–7 d | Medium |
| WP-S004R-01R | Review Foundation Remediation | F-01, F-02 (input to F-13) | ST-01R.1–01R.4 | T-01R.* | 01 | 1.5–3 d | Low |
| WP-S004R-02 | Review Persistence Foundation (in-memory) | F-03 | ST-02.1–02.5 | T-02.* | 01 (01R should finish first) | 3–5 d | Medium |
| WP-S004R-02R | Review Persistence Migration to EF Core/PostgreSQL (Post-MVP) | F-03 | ST-02R.1 | T-02R.* | 02 | 5–8 d | High |
| WP-S004R-03 | Authorization, Contracts & Errors | F-05, F-15 | ST-03.1–03.4 | T-03.* | 01 | 3–5 d | High |
| WP-S004R-04 | Review Creation | F-04 | ST-04.1–04.4 | T-04.* | 01, 02 | 4–6 d | High |
| WP-S004R-05 | Review Queue & Statistics | F-06, F-14 | ST-05.1–05.4 | T-05.* | 02, 03, 04 | 4–6 d | Medium |
| WP-S004R-06 | Review Workspace | F-07 | ST-06.1–06.2 | T-06.* | 01, 02, 03 | 4–6 d | Medium |
| WP-S004R-07 | Review Locking | F-08 | ST-07.1–07.4 | T-07.* | 02, 03, 06 | 4–6 d | High |
| WP-S004R-08 | Draft, Approve, Reject | F-09, F-10, F-11 | ST-08.1–08.4 | T-08.* | 07 | 7–10 d | Medium |
| WP-S004R-09 | Review Assignment | F-12 | ST-09.1–09.2 | T-09.* | 03, 07 | 3–4 d | Medium |
| WP-S004R-10 | Review Audit Trail | F-13 | ST-10.1–10.4 | T-10.* | 02 (verify after 04, 07, 08, 09) | 6–9 d | High |
| WP-S004R-11 | OpenAPI & Hardening | F-15, F-16 | ST-11.1–11.4 | T-11.* | 05–10 | 4–6 d | Medium |

Total sequential effort 49–73 days (plus 1.5–3 days for WP-S004R-01R); with the parallelism in §12 the calendar span is shorter.

### Per-package record

**WP-S004R-01R — Review Foundation Remediation** (remediation of the WP-S004R-01 Architecture Gate Review; findings R1–R4)
- **Purpose:** Make the Review domain events audit-complete, emit every required event, make review snapshots immutable, and close the test gaps, so persistence (WP-S004R-02) and audit (WP-S004R-10) are built on final event shapes without rework.
- **Scope:** Domain layer and unit tests only: T-01R.1.* (R1), T-01R.2.* (R2), T-01R.3.* (R4), T-01R.4.* (R3).
- **Included stories:** ST-01R.1, ST-01R.2, ST-01R.3, ST-01R.4.
- **Dependencies:** WP-S004R-01 delivered.
- **Acceptance criteria:**
  1. ReviewCreated carries the initial summary; ReviewApproved the final summary and approval notes; ReviewRejected the rejection notes; ReviewDraftSaved the notes before and after and the updated summary; FieldModified the LocationMetadata before and after; ReviewLocked a `Renewed` flag; ReviewUnlocked an `Expired` flag.
  2. `Start()` raises ReviewAssigned when it assigns the caller; an expired lock cleaned up raises ReviewUnlocked with `Expired=true`; every state, assignment and lock change raises an event.
  3. Mutating anything returned by or passed to the aggregate (OriginalFields, ApprovedData.Fields, draft snapshots, supplied field objects) never changes aggregate state.
  4. Event payload, lock renewal, lock expiration, confidence range, snapshot immutability and audit completeness tests exist and pass; all WP-S004R-01 tests still pass.
  5. No public behaviour signature, state transition rule or summary rule changes beyond the payload additions above.
- **Definition of Done:** Common DoD plus: no change outside `BoldIdp.Domain/Reviews` and `tests/BoldIdp.UnitTests/Reviews`; the behaviour-to-event table recorded in evidence; solution builds, architecture tests pass.
- **Estimated effort:** 1.5–3 days. **Risk:** Low (domain-only; existing tests guard behaviour; the main hazard is event record changes touching all constructors and tests).
- **Implementation order:** (1) T-01R.1.1 and T-01R.2.1 and T-01R.3.1 write failing tests; (2) T-01R.1.2–1.8 payloads; (3) T-01R.2.2–2.4 emission; (4) T-01R.3.2–3.3 immutability; (5) T-01R.4.1–4.5 remaining tests and regression run. Steps 2–4 are independent of each other after step 1.
- **Excluded (future packages):** R5 specification decisions (S2/S5 recorded in the spec; the Approve rule change for S5 is not part of this package), R6 harness and coverage tooling, R7 retirement of the legacy `ReviewStatus` enum and legacy status normalisation.

For each package: **Purpose · Scope · Included Stories/Tasks · Dependencies** are as in the table above and §3–4. **Acceptance Criteria** = union of the ACs of the listed stories/features. **DoD** = Common DoD + the extras below.

| WP | Purpose | Scope (in / out) | Acceptance Criteria (summary) | DoD extras |
|----|---------|------------------|-------------------------------|-----------|
| 01 | Establish the single workflow model | In: aggregate, enums, state machine, events, summary calculator. Out: persistence, HTTP, audit storage | F-01 and F-02 AC | Domain tests cover every §6.3 transition and §5 rule |
| 02 | Store reviews behind repository contracts | In: three repository contracts, thread-safe in-memory implementations, lock and audit abstractions, tests. Out: EF Core, PostgreSQL, DbContext, migrations (WP-02R), document binaries | Updated WP-02 AC (below) | Tenant isolation, rowVersion conflict, one-lock-winner and expiry tests pass |
| 03 | Secure and uniform API surface | In: permissions, tenant guard, DTO conventions, ProblemDetails, validation. Out: endpoints | F-05 AC; F-15 conventions incl. 409 definition | One test per error status; matrix test green |
| 04 | Turn extractions into reviews | In: handler, reasons, §1.5 resolution, duplicate guard. Out: external create endpoint, schema ownership | F-04 AC | T-04.0 confirmation recorded; creation-rule tests pass |
| 05 | Queue views and counts | In: `GET /reviews`, `GET /reviews/stats`. Out: manual priority, SLA, repository fields | F-06, F-14 AC | Four views verified; stats equal queue counts |
| 06 | Single-call Human Validation Center payload | In: workspace endpoint. Out: locking/starting, new field contracts | F-07 AC | No side effects; ≤ 1 s for 500 fields |
| 07 | Prevent concurrent modification | In: lock/unlock, expiry, force unlock, rowVersion check (§4.1.1). Out: sweep as correctness dependency | F-08 AC | Concurrency tests pass |
| 08 | Complete the reviewer's work | In: draft, approve (§1.5), reject, event publication. Out: assignment, escalation | F-09, F-10, F-11 AC | Transition, partial draft, revert, approval and reject rule tests pass; split option 08a Draft / 08b Approve+Reject if > 10 d |
| 09 | Route reviews to reviewers | In: assign/reassign. Out: auto-assignment, notifications beyond existing service | F-12 AC | §2.7 rules verified incl. 422 and forced release |
| 10 | Prove who changed what | In: writer for ten events, field-level changes, query, export, HMAC, retention. Out: compliance reports | F-13 AC | End-to-end coverage test (T-10.5.1) passes |
| 11 | Release readiness | In: OpenAPI, performance, security, observability. Out: new functionality | F-15 final, F-16 AC | Measured evidence stored; OpenAPI validates |

---

## 6. Dependency Graph

```text
WP-01 Foundation ──► WP-01R Remediation (should finish before 02; must finish before 10)
  ├──► WP-02 Persistence ──┬──► WP-04 Creation ──► WP-05 Queue & Stats ─────────────┐
  │                        ├──► WP-06 Workspace ──► WP-07 Locking ─┬─► WP-08 Draft/Approve/Reject ─┤
  │                        │                                        └─► WP-09 Assignment ───────────┤
  │                        └──► WP-10 Audit (writer early; verified after 04,07,08,09) ─────────────┤
  └──► WP-03 Authorization & Contracts ──► (05, 06, 07, 09)                                         ▼
                                                                                          WP-11 OpenAPI & Hardening
```

**Blocking dependencies:** T-01.0 (field contract) blocks all of WP-01; T-04.0 (resolved by D1-D5) no longer blocks WP-04; WP-02 blocks every persisted feature; WP-07 blocks WP-08 and WP-09; WP-03 blocks all endpoints.

---

## 7. CQRS Mapping

| Operation | Type | Feature | Story | WP | Domain events |
|-----------|------|---------|-------|----|---------------|
| CreateReviewCommand (internal) | Command | F-04 | ST-04.1 | 04 | ReviewCreated |
| GetReviewQueueQuery | Query | F-06 | ST-05.1 | 05 | – |
| GetReviewStatsQuery | Query | F-14 | ST-05.4 | 05 | – |
| GetReviewWorkspaceQuery | Query | F-07 | ST-06.1 | 06 | – |
| AcquireReviewLockCommand | Command | F-08 | ST-07.2 | 07 | ReviewLocked, ReviewStarted (when starting) |
| ReleaseReviewLockCommand | Command | F-08 | ST-07.3 | 07 | ReviewUnlocked |
| StartReviewCommand (implicit, via lock or first draft) | Command | F-08/F-09 | ST-07.2, ST-08.1 | 07, 08 | ReviewStarted |
| SaveReviewDraftCommand | Command | F-09 | ST-08.1 | 08 | ReviewDraftSaved, FieldModified (per field) |
| ApproveReviewCommand | Command | F-10 | ST-08.2 | 08 | ReviewApproved, FieldModified (per changed field), ReviewUnlocked |
| RejectReviewCommand | Command | F-11 | ST-08.3 | 08 | ReviewRejected, ReviewUnlocked |
| AssignReviewCommand | Command | F-12 | ST-09.1 | 09 | ReviewAssigned |
| ReassignReviewCommand | Command | F-12 | ST-09.2 | 09 | ReviewReassigned, ReviewUnlocked (forced, if locked) |
| GetReviewAuditQuery | Query | F-13 | ST-10.3 | 10 | – |

Consumers: audit handlers (WP-10) subscribe to all ten events; downstream processing subscribes to ReviewApproved and ReviewRejected (WP-08, ST-08.4).

---

## 8. Database Mapping

| Area | Responsibility | Implemented in | Used by |
|------|----------------|----------------|---------|
| Review | Workflow state, reason, issue count, confidence, assignment, timeline, notes, RowVersion | WP-02 (ST-02.1, 02.5) | all |
| ReviewReason | All applicable reasons (filter/analytics) | WP-02 (ST-02.1) | WP-04, 05 |
| ReviewField | Original snapshot, draft and approved values, validationStatus, locationMetadata, source, confidence | WP-02 (ST-02.2) | WP-04, 06, 08 |
| ReviewLock | Owner, acquired, expires; atomic acquisition | WP-02 (ST-02.3); behaviour WP-07 | WP-07, 08, 09 |
| ReviewAudit | Append-only entries, field-level changes, HMAC | WP-02 (ST-02.4); writer WP-10 | WP-10 |

All tables carry TenantId; migrations are reversible. No document binaries or repository/processing-lifecycle data.

---

## 9. API Mapping

| API | Feature | Story | WP | Permission | Errors |
|-----|---------|-------|----|-----------|--------|
| GET `/api/v1/reviews` | F-06 | ST-05.1–05.3 | 05 | Review.Read | 400, 401, 403 |
| GET `/api/v1/reviews/{reviewId}/workspace` | F-07 | ST-06.1–06.2 | 06 | Review.Read | 401, 403, 404 |
| POST `/api/v1/reviews/{reviewId}/lock` | F-08 | ST-07.2 | 07 | Review.Work | 401, 403, 404, 409, 423 |
| POST `/api/v1/reviews/{reviewId}/unlock` | F-08 | ST-07.3 | 07 | Review.Work / Review.ForceUnlock | 401, 403, 404, 409, 423 |
| POST `/api/v1/reviews/{reviewId}/draft` | F-09 | ST-08.1 | 08 | Review.Work | 400, 401, 403, 404, 409, 422, 423 |
| POST `/api/v1/reviews/{reviewId}/approve` | F-10 | ST-08.2 | 08 | Review.Work | 401, 403, 404, 409, 422, 423 |
| POST `/api/v1/reviews/{reviewId}/reject` | F-11 | ST-08.3 | 08 | Review.Work | 401, 403, 404, 409, 422, 423 |
| POST `/api/v1/reviews/{reviewId}/assign` | F-12 | ST-09.1 | 09 | Review.Assign | 400, 401, 403, 404, 409, 422 |
| POST `/api/v1/reviews/{reviewId}/reassign` | F-12 | ST-09.2 | 09 | Review.Assign (+ Review.Manage if locked) | 400, 401, 403, 404, 409, 422 |
| GET `/api/v1/reviews/{reviewId}/audit` | F-13 | ST-10.3 | 10 | Review.Audit.Read | 400, 401, 403, 404 |
| GET `/api/v1/reviews/stats` | F-14 | ST-05.4 | 05 | Review.Read | 401, 403 |
| Audit export (CSV/JSON, §8.4) | F-13 | ST-10.4 | 10 | Review.Audit.Read | – |

Mutating operations (draft, approve, reject, assign, reassign) submit `rowVersion`; workspace returns `ETag`; `If-Match` is not required in V1 (§4.1.1). 409 `state-conflict` covers invalid transitions and rowVersion mismatches (§2.11).

---

## 10. Test Strategy

Legend: U = unit, I = integration, C = concurrency, A = audit, Z = authorization. "n/a" means not applicable for that feature.

| Feature | U (required) | I (required) | C (required) | A (required) | Z (required) |
|---------|--------------|--------------|--------------|--------------|--------------|
| F-01 | Every transition, invariant, event raised | n/a | RowVersion changes on each mutation | Event payload carries before/after data | n/a |
| F-02 | Counts, issueCount, confidence, rounding, revert, empty | n/a | n/a | n/a | n/a |
| F-03 | Mapping | Round trip, tenant filter, migration up/down, indexes | Stale RowVersion fails; parallel lock insert one winner | Audit store has no update/delete | Cross-tenant returns nothing |
| F-04 | Reason precedence, sole ManualReviewRequired, required-field resolver (null/empty/Missing/optional) | Event → review; duplicate event; re-extraction | Duplicate concurrent events create one active review | ReviewCreated entry | Tenant of event honoured |
| F-05 | Policy registry, role lookup | Pipeline: 401/403/404 | n/a | Denied attempts logged | Full endpoint × permission matrix |
| F-06 | Filter, sort, priority order | Four views, paging bounds (400), no forbidden fields | n/a | n/a | Review.Read required; tenant isolation |
| F-07 | Overlay mapping, ETag | Contract incl. `locationMetadata`; 500-field timing; no side effects | Reads during writes see consistent rowVersion | n/a | Review.Read required; 404 other tenant |
| F-08 | Lock service rules, expiry | Acquire/renew/423/409; unlock 204 idempotent; resume from draft | Parallel acquire; expiry takeover; previous-owner write → 423; rowVersion mismatch → 409 | ReviewLocked, ReviewUnlocked(forced), ReviewStarted | Work vs ForceUnlock; non-owner unlock denied |
| F-09 | Partial/revert/notes/limits validators | Endpoint matrix 200/400/409/422/423; implicit start; original untouched | Two drafts same rowVersion → one 409; lock lost mid-save | ReviewDraftSaved + one FieldModified per field | Review.Work required |
| F-10 | Required-field and unresolved-status evaluation | Approve from InReview; NeedsReview → 409; 422 per-field errors; ApprovedData shape; event published | Approve vs concurrent draft/reject | ReviewApproved, FieldModified | Review.Work; lock owner only |
| F-11 | Validators | Reject from InReview; draft retained; event flag; async follow-up | Reject vs concurrent approve: one wins | ReviewRejected | Review.Work; lock owner only |
| F-12 | Rule evaluation | Assign/reassign states; 422 non-reviewer/other tenant; 409 terminal; forced lock release keeps draft | Concurrent assign: one 409 | ReviewAssigned, ReviewReassigned, forced ReviewUnlocked | Review.Assign; Review.Manage for locked |
| F-13 | Diff, HMAC | Writer in same transaction (rollback leaves none); query filters/paging; export | Concurrent writes preserve order and completeness | All ten events, before/after, replay of field history | Review.Audit.Read; tenant |
| F-14 | Aggregation | Counts equal queue totals | n/a | n/a | Review.Read; tenant |
| F-15 | Validators | One reproduction per documented status; unknown property rejection; OpenAPI validation | n/a | n/a | 401/403 shapes |
| F-16 | n/a | Load (P95/P99), health | Load with parallel reviewers | Audit not suppressed under load | Security review |

Test-first: tests for each story are authored from the spec before implementation. A suite that cannot run is `NOT RUN`, not pass.

---

## 11. Traceability Matrix

### 11.1 Objectives (§15)
| Specification Objective | Feature | Stories | WP |
|-------------------------|---------|---------|----|
| Human Validation Center | F-07, F-01 | ST-06.1, 06.2, 01.1 | 06, 01 |
| Needs Review Queue | F-06 | ST-05.1–05.3 | 05 |
| In Review Queue | F-06 | ST-05.1–05.3 | 05 |
| Approved Queue | F-06 | ST-05.1–05.3 | 05 |
| Rejected Queue | F-06 | ST-05.1–05.3 | 05 |
| Review Reasons | F-04, F-06 | ST-04.2, 05.1 | 04, 05 |
| Validation Issues | F-02, F-07 | ST-01.4, 06.2 | 01, 06 |
| Confidence Verification | F-02, F-07 | ST-01.4, 06.2 | 01, 06 |
| Highlight Navigation (`locationMetadata`) | F-07 | ST-06.2 | 06 |
| Save Draft | F-09 | ST-08.1 | 08 |
| Approve | F-10 | ST-08.2 | 08 |
| Reject | F-11 | ST-08.3 | 08 |
| Assignment | F-12 | ST-09.1, 09.2 | 09 |
| Audit Trail | F-13 | ST-10.1–10.4 | 10 |
| Responsive Client Integration | F-06, F-07, F-15 | ST-05.3, 06.2, 03.2, 11.1 | 05, 06, 03, 11 |
| No Repository Duplication | F-06, F-07, F-03 | ST-05.3, 06.2, 02.2 | 05, 06, 02 |

### 11.2 Other specification requirements
| Spec § | Requirement | Feature | Stories | WP |
|--------|-------------|---------|---------|----|
| 1.1 | Reuse extraction field model | F-01, F-03, F-07 | ST-01.1, 02.2, 06.2, 03.2 | 01, 02, 06, 03 |
| 1.2 | `locationMetadata` sole bounding region | F-03, F-07 | ST-02.2, 06.2, 03.2 | 02, 06, 03 |
| 1.3 | ReviewStatus vs ValidationStatus | F-01 | ST-01.1 | 01 |
| 1.4 | Reason framework: creation, routing, analytics, filtering, prioritization | F-04, F-06, F-14 | ST-04.2, 05.1, 05.2, 05.4 | 04, 05 |
| 1.5 | Required field resolution (schema-owned) | F-04, F-10 | ST-04.3, 08.2 | 04, 08 |
| 2.1–2.9 | API contracts | F-06–F-14 | see §9 | 05–10 |
| 2.11 | ProblemDetails, validation, OpenAPI readiness | F-15 | ST-03.2–03.4, 11.1 | 03, 11 |
| 3 | Aggregate and events | F-01 | ST-01.1–01.3 | 01 |
| 4, 4.1.1 | Locking and concurrency control | F-08 | ST-07.1–07.4 | 07 |
| 5 | Summary model | F-02 | ST-01.4 | 01 |
| 6 | State machine | F-01 | ST-01.2 | 01 |
| 7 | Queue design | F-06, F-14 | ST-05.* | 05 |
| 8 | Audit | F-13 | ST-10.* | 10 |
| 9 | CQRS | F-04–F-14 | see §7 | 04–10 |
| 10 | Authorization | F-05 | ST-03.1 | 03 |
| 11 | Persistence | F-03 | ST-02.* | 02 |
| 12–13 | Phases, NFRs | F-16 | ST-11.2–11.4 | 11 |
| 14 | Future enhancements | – | Excluded (see §13) | – |

---

## 12. Recommended Execution Order

| Step | Package | Type | Notes |
|------|---------|------|-------|
| 1 | WP-S004R-01 | Sequential | Start with T-01.0 contract confirmation |
| 1a | WP-S004R-01R | Sequential, before 02 | Remediation; finish before persistence to avoid rework; hard prerequisite of WP-S004R-10 |
| 2 | WP-S004R-02 | Parallel with 03 | Persistence |
| 2 | WP-S004R-03 | Parallel with 02 | Needs only WP-01 |
| 3 | WP-S004R-04 | Sequential | T-04.0 resolved; start with T-04.1.0 |
| 4 | WP-S004R-05 | Parallel with 06 | – |
| 4 | WP-S004R-06 | Parallel with 05 | – |
| 5 | WP-S004R-07 | Sequential | Gate for all workflow actions |
| 6 | WP-S004R-08 | Parallel with 09 | Split 08a/08b if > 10 d |
| 6 | WP-S004R-09 | Parallel with 08 | – |
| 7 | WP-S004R-10 | Sequential | Writer and handlers may start after WP-02 against WP-01 events; end-to-end verification (T-10.5.1) last |
| 8 | WP-S004R-11 | Sequential | Final measurement |

- **Critical path:** 01 → 01R → 02 → 04 → 06 → 07 → 08 → 10 → 11.
- **Sequential packages:** 01, 04, 07, 10, 11.
- **Parallel groups (only if separately staffed; the harness keeps one task in flight):** {02, 03}, {05, 06}, {08, 09}.
- **Blocking dependencies:** see §6.
- **Spec phase mapping:** Phase 1 = WP 01–06; Phase 2 = WP 07–08; Phase 3 = WP 09–10; Phase 4 = WP 11.

---

## 13. Out of Scope (not in any work package)

- Comments, mentions, workspace chat
- Collaborative / real-time editing, SignalR collaboration, real-time sync
- Multi-reviewer collaboration, workspace participants and roles, shared review sessions
- Escalation workflow (`Escalated` state, `/escalate`)
- Manual priority management, SLA tier management, auto-assignment / skills routing, bottleneck analytics
- Removed endpoints: `GET /reviews/{id}`, `GET /reviews/workspace/{workspaceId}/active`, `POST /reviews/{id}/escalate`, `/review-queue`, `/review-queue/{id}/prioritize`, `/review-queue/stats`
- `ReviewWorkspace` aggregate; `Pending` / `InProgress` states; `boundingBoxReference` contracts
- Compliance report generation beyond audit export
- `If-Match` header support (future, §4.1.1)

Single-reviewer `notes` on draft/approve/reject are in scope and are not comments.

## Open items for execution (flagged, not decided here)
1. T-01.0: extraction field contract must provide stable `fieldId` and the eight properties.
2. T-04.0: RESOLVED (D1-D5, spec 1.6-1.10).
3. Schema evaluation lifecycle: RESOLVED (D5): creation and approval (spec 1.10).
4. Whether an optional field with no value counts toward `missingFields`/`issueCount` is not specified (§5 counts by `validationStatus`); T-01.4.1 should record the chosen reading with the spec owner.
5. WP-S004R-01R: spec decisions S2 (403 for assignment ownership) and S5 (only required Missing fields block approval) are now in the spec. The WP-S004R-01 `Approve` behaviour still blocks on any NeedsReview/Missing field, which conflicts with S5. This is excluded from WP-S004R-01R (R5) and must be scheduled explicitly (recommended: first task of WP-S004R-08, or a separate follow-up before it).
6. R6 (harness and coverage tooling) and R7 (legacy `ReviewStatus` enum retirement and legacy validation status normalisation) are unscheduled; assign them to WP-S004R-02 / WP-S004R-04 or a dedicated package.


---

## Amendment: In-Memory-First Persistence (supersedes database-first F-03 / WP-S004R-02)

Decision D-S004R-02-01 is closed: persistence follows the S-003A pattern. Application -> `IReviewRepository` / `IReviewLockRepository` / `IReviewAuditRepository` -> in-memory (Phase 1) -> EF Core/PostgreSQL (Phase 2, WP-S004R-02R, Post-MVP). Repository contracts are the contractual boundary; Domain and Application do not change when storage is replaced.

**WP-S004R-02 acceptance criteria (replaces previous):** review, lock and audit repository contracts created; `InMemoryReviewRepository`, `InMemoryReviewLockRepository`, `InMemoryReviewAuditRepository` implemented on `ConcurrentDictionary`; thread-safe, fully asynchronous; application depends only on abstractions; review retrieval, update and listing supported; lock lifecycle (acquire, renew, release, expiry, ownership) supported; audit persistence and history supported; `ReviewRepositoryTests`, `ReviewLockRepositoryTests`, `ReviewAuditRepositoryTests` implemented and green; no EF Core or PostgreSQL dependency.

**Phase 1 limitations (explicit):** locks and data are process-local and lost on restart; rowVersion is an in-memory token; no queue indexes; no HMAC/retention enforcement beyond the contract. These are resolved by WP-S004R-02R.

**Dependency chain:** WP-01R -> WP-02 -> WP-03 -> WP-04 ... WP-11. Future: WP-02R -> production persistence upgrade. WP-02 is no longer blocked by database decisions.

## Status Log
- WP-S004R-01R: COMPLETED_WITH_RISKS (domain remediation; 5 pre-existing integration test failures unrelated).
- WP-S004R-02 (Phase 1, in-memory): COMPLETED. Contracts `IReviewRepository`, `IReviewLockRepository`, `IReviewAuditRepository` in `BoldIdp.Application/Abstractions/Repositories`; `ReviewAudit` in Domain; in-memory implementations and DI registration in Infrastructure; tests in `tests/BoldIdp.UnitTests/Reviews/Persistence`. Known Phase 1 limits: locks and audit are process-local; the in-memory `RowVersion` is not maintained (stale-version checks move to WP-S004R-07 handlers / WP-S004R-02R); `Review.Lock` on the aggregate and `IReviewLockRepository` are two lock representations, to be reconciled by WP-S004R-07.
- WP-S004R-03 (Authorization, Contracts & Errors): COMPLETED_WITH_RISKS. Code in `BoldIdp.Application/Reviews/{Authorization,Contracts,Errors,Validation}`; six policies registered in `Program.cs`; 60 new unit tests. Not wired yet (no review endpoints exist): ProblemDetails mapper is not hooked into middleware, the `permission` claim has no producer in the placeholder auth handler, and no `IReviewerRoleLookup` implementation is registered. These belong to the endpoint packages (WP-05 onward) / platform auth.


## WP-S004R-04 update (decisions D1-D5 resolved)
Scope now includes: review event subscriber, review creation handler, reason evaluator, schema resolver adapter, threshold resolver adapter, duplicate active review guard, review creation validation.

**Acceptance criteria added:** ExtractionCompletedEvent consumed; review created through the event workflow; schema service integrated; tenant threshold provider integrated; ManualReviewRequired supported; reason evaluation implemented; duplicate active review prevention implemented; ReviewCreated event raised; unit tests implemented; integration tests implemented; architecture boundaries enforced.

**Out of scope, unchanged:** concrete implementations of `IExtractionSchemaService` and `ITenantReviewConfigurationProvider` belong to S-002R / tenant configuration; WP-04 provides the consumer-side adapters and in-memory test doubles only. The approval-time schema re-check (D5 stage 2) is implemented in WP-S004R-09 using the same resolver.

- WP-S004R-04 (Review Creation): COMPLETED_WITH_RISKS. Code in `BoldIdp.Application/Reviews/Creation/` (contracts per spec 1.6-1.8, `ReviewReasonEvaluator`, `RequiredFieldResolver`, `CreateReviewCommand` + handler + validator, `DuplicateActiveReviewGuard`, `ExtractionCompletedSubscriber`). Tests: `Reviews/Creation/ReviewCreationTests.cs`. Open: no production `IExtractionSchemaService` / `ITenantReviewConfigurationProvider` implementations are registered (owned by S-002R / tenant config), and nothing publishes `ExtractionCompletedNotification` yet (producer owned by S-002R). The duplicate guard is process-local (in-memory Phase 1) and uses `ListAsync`, a scan.

- WP-S004R-03R/04R Stabilization Pack: COMPLETED_WITH_RISKS. WP-03 R1 (`permission` claims from the placeholder auth handler), R2 (`ReviewTenantGuard` + `IReviewerRoleLookup` in DI), R3 (`ReviewProblemDetailsMiddleware` on `/api/v1/reviews`), R7 (spec 10.1 authorization model). WP-04 R1 (spec 1.11 clarifications; D1-D5 already in 1.6-1.10), R2 (`IPlaceholderReviewDependency`, startup warnings, `/health/ready` Degraded), R7 (spec 1.6.1 notification contract). Tests: `ReviewStabilizationTests` (12). Deviation recorded: the six spec permissions are kept; requested Review.Queue.Read/View/Approve/Reject were not added (would change spec 10).
- WP-S004R-05 Queue & Stats: COMPLETED_WITH_RISKS. `GET /api/v1/reviews` and `GET /api/v1/reviews/stats` (Review.Read, tenant from token, problem+json), derived priority, queue DTO limited to approved fields; stats counts verified equal to queue totals. Open: Phase 1 in-memory filtering (index/perf tuning in WP-02R/11), enum serialization on the queue DTO is local rather than global.
- WP-S004R-05R Review Queue Stabilization: COMPLETED. R1 guid placeholder identity (spec 10.2), R2 default ordering (D-S004R-05-Ordering-001, spec 2.1/7.2), R3 assumptions (spec 7.4), R4 `IReviewPrincipalResolver` (WP-06+ controllers must use it), R5 binding errors → problem+json 400, R6 tests, R7 Phase 2 requirements below, R8 `GetReviewQueueQueryValidator`.
- **WP-S004R-02R additions (queue persistence, from WP-05 gate R7):**
  - Queue contract: replace `ListAsync`-then-filter with a query method taking tenant, statuses[], reasons[], assignee, search, updated range, sort key/direction (including the default order and derived priority) and page/pageSize, returning (items, totalCount). Statistics: grouped counts by status and reason (reason via the child table), average of completedAt-startedAt, min createdAt for NeedsReview — computed in the database and equal to queue totals.
  - Indexes: `(TenantId, ReviewStatus, CreatedAt DESC, Id)` (default queue); `(TenantId, ReviewStatus, UpdatedAt DESC)`; `(TenantId, AssignedTo, ReviewStatus)` (my reviews); `(TenantId, CreatedAt)`; `ReviewReason(ReviewId, Reason)` with `(Reason, ReviewId)` for the reason filter; a priority sort key (reason weight, IssueCount DESC, CreatedAt) as a computed/stored column or equivalent; search on DocumentName per tenant (trigram or equivalent).
  - Performance requirement: queue P95 < 500 ms and stats P95 < 500 ms on the seeded volume (F-06), measured in ST-11.2.

Note (WP-S004R-06R): workspace remediation done; see .agent/decisions/D-S004R-06-01.md and .agent/plans/S-004R-WP06R-Smoke-Triage.md.

Note (WP-S004R-07R): see .agent/decisions/D-S004R-07-01-Locking-Concurrency.md, D-S004R-07-02-Domain-Event-Lifecycle.md and .agent/plans/S-004R-Ownership-Register.md. WP-08 AC added: rowVersion changes on every mutation (T-08.5.1).

Note (WP-S004R-08R): gate findings closed. Event consumer + re-extraction queueing (T-08.4.1 complete), replayable audit recovery, mandatory drain, domain-owned required-field errors, missing tests, smoke triage (.agent/evidence/WP-S004R-08-Smoke-Triage.md), decisions D-S004R-08-01/-02/-03. Next: WP-S004R-09 Assignment.


Note (WP-S004R-08R2): see .agent/decisions/D-S004R-08-04-Event-Reliability-And-Outbox.md and .agent/evidence/API-SMOKE-OWNERSHIP.md.
- **WP-S004R-02R additions (outbox, from D-S004R-08-04):** `ReviewOutbox` and `ReviewEventDeadLetter` tables and migrations; aggregate + audit + outbox rows in one transaction; EF implementations of `IReviewFailedEventStore` and `IReviewDeadLetterStore`; unique idempotency index `(TenantId, ReviewId, CorrelationId, EventType)`.
- **WP-S004R-10 additions:** audit written in the same transaction as the outbox; background publisher with retry from `NextAttemptAtUtc`; dead-letter inspection/replay; metrics and alert on dead-letter growth; schedule `ReviewFailedEventRetrier` until the outbox replaces it.
- **Technical debt (after WP-S004R-08R2):**
  - Resolved: publish failure after audit (recorded, retryable), consumer retry (3 attempts, exponential), dead letter, ETag test coverage.
  - Deferred / Production only: in-memory channel, failed-event and dead-letter stores (lost on restart); retrier not scheduled automatically.
  - Architecture debt: outbox migration (WP-S004R-02R / WP-S004R-10); idempotency kept in process memory.
  - Operational debt: dead-letter replay tooling, metrics, alerts; 5 ApiSmokeTests failures owned by the documents module (not blocking S-004R).

Note (WP-S004R-08R3): see .agent/decisions/D-S004R-08-05-Retry-Ownership-And-Failure-Recording.md and .agent/evidence/API-SMOKE-OWNERSHIP.md.
- **WP-S004R-02R additions (from D-S004R-08-05):** the outbox publisher replaces `ReviewFailedEventRetryHostedService`; `ReviewEventDeadLetter` gets index `(TenantId, ReviewId)` and every support query takes a tenant; the "record failure then fail the request" case disappears because the outbox row is written in the aggregate transaction.
- **WP-S004R-10 additions:** expose tenant-scoped failed-event and dead-letter queries only through authorized endpoints; alert on `ReviewEventRecordingException` (Critical log) and on dead-letter growth; retry sweep options become configuration (`ReviewEventRetryOptions`).
- **Technical debt (WP-08R3):** Resolved - automatic failed-event retry, dead letter after max retries, recording-failure rule, cancellation coverage, tenant-scoped stores. Deferred / Architecture debt - in-memory stores and channel (Phase 2 outbox). Operational debt - `RetrySweepIntervalSeconds`/`MaxRetryCount` are code defaults, not yet bound to configuration; consumer retry waits block the single consumer. Production only - restart loses in-memory failed/dead-letter state.

## WP-S004R-09 remediation (decisions D-S004R-09-01..04)
- Closed R1-R7: endpoint tests (`ReviewAssignmentApiTests`), behaviour/ownership/schema-recheck unit tests, `notes` audited, same-reviewer reassign = 409, assign-to-self allowed, reassign reason free text 1-100, approval-time schema recheck treats absent required fields as Missing.
- **B-S004R-09-NAME (deferred):** populate `assignedToName` once a user directory service exists (S-002R / platform). Until then it is `null`. Owner: platform user directory. Not blocking WP-10.

- WP-S004R-10 Remediation Package A (R1-R3): COMPLETED. **HMAC (T-10.4.1):** `AuditIntegrityService` signs every audit entry in `ReviewEventDrain` with HMAC-SHA256 over a length-prefixed canonical payload (id, review, tenant, event type, actor, UTC time, sorted metadata; `Sequence` excluded); `Signature` + `SignatureKeyId` persist on `ReviewAudit`. Keys come only from configuration/environment (`Audit:Integrity:Keys:{keyId}` base64 >= 32 bytes, `ActiveKeyId`; env `Audit__Integrity__Keys__k1`); startup fails closed without a key; `AllowEphemeralKey` is Development-only. Rotation: retired keys stay in `Keys`, new entries use `ActiveKeyId`. Verification uses constant-time comparison. **Retention (T-10.4.2):** `AuditRetentionOptions` (`Audit:Retention:RetentionYears`, default 7, valid 7-100, env `Audit__Retention__RetentionYears`), exposed via `IAuditRetentionPolicy` and in exports; configuration only, no physical deletion. **Export (T-10.4.3):** `GET /api/v1/reviews/{reviewId}/audit/export?format=json|csv&eventType&fieldId&from&to` (`Review.Audit.Read`, tenant from token, unpaged ascending); every exported entry is verified and the export fails (500 `audit-integrity-failure`) if any entry is unsigned or tampered; CSV neutralises formula injection. Both audit endpoints now require a valid user id (401). Tests: 32 unit (`Reviews/Audit`, `ReviewAuditQueryTests`) + 4 integration (`ReviewAuditApiTests`). Remaining under R4-R8: replay test, end-to-end coverage test, repository-level paging/fieldId. Report: `WP-S004R-10-REMEDIATION-REPORT.md`.

- WP-S004R-11 (OpenAPI & Hardening): COMPLETED_WITH_RISKS. OpenAPI 3.1 (Swashbuckle 10.1.7, Microsoft.OpenApi pinned 2.7.5 for GHSA-v5pm-xwqc-g5wc), operationId and removed-endpoint tests, `ReviewMetricsMiddleware`, health tests, in-process load evidence (ramp of 1000 users: P95 2.5 ms, P99 6.7 ms; simultaneous burst: P95 364 ms), coverage 99% on review code, 0 vulnerable packages. T-11.2.2 (index tuning) deferred to WP-S004R-02R. Report: `WP-S004R-11-REPORT.md`.
