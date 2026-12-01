# S-004R Feature Decomposition

**Source (single source of truth):** `openspec/architecture/review-experience/S-004R-Enterprise-Review-Experience.md` (v2.0)
**Scope:** Server-side (IDP Server Web API) only. No code, SQL or design changes. Section references (§) point to the specification.
**Consumers:** `.agent/workflows/backlog-workflow.md`, `.agent/workflows/execute-work-package.md`
**Note on path:** the repository's control-plane directory is `.agent/`, so this plan lives at `.agent/plans/` (the request wrote `agent/plans/`).

---

## 1. Feature Overview

S-004R delivers the **Human Validation Center** back end: a tenant-scoped review capability that turns extraction results needing human attention into `Review` aggregates, exposes them as four queue views, lets one reviewer at a time lock, edit (draft), approve or reject them, and records a field-level audit trail.

| Capability | Spec |
|-----------|------|
| Review aggregate + state machine `NeedsReview → InReview → Approved/Rejected` | §3, §6 |
| Reuse of the extraction field model; `locationMetadata` as the sole bounding region | §1.1, §1.2 |
| ReviewStatus vs. field ValidationStatus separation | §1.3 |
| Review Reason framework (creation, routing, prioritization) | §1.4 |
| 11 REST operations + ProblemDetails/OpenAPI conventions | §2 |
| Pessimistic locking + `rowVersion` | §4 |
| Summary model | §5 |
| Audit (10 events, field-level before/after) | §8 |
| CQRS, authorization, persistence | §9, §10, §11 |

Feature discovery went beyond the suggested list. Additional features found in the spec: **Review State Machine** (separate from the aggregate shell, because transitions are shared by every command), **Error Contracts / ProblemDetails** (§2.11), **Idempotency by `correlationId`** (§2.3, §2.11), **Audit Export** (§8.4), **Domain Event Publication** (§3.2), **Non-functional Hardening** (§12 phase 4, §13).

---

## 2. Feature Inventory

Priority: P0 = blocks everything, P1 = core flow, P2 = completes V1. Complexity/Risk: L/M/H.

### F-01 Review Foundation (Domain)
- **Purpose:** Review aggregate root, enums, state machine, invariants, domain events.
- **Business Value:** Single, correct workflow model that every other feature builds on.
- **Scope:** `Review` aggregate (§3.1), `ReviewStatus`, `ReviewReason`, field `ValidationStatus` enums (§1.3), transition rules (§6.3), invariants (terminal immutability, `ApprovedData` non-null iff Approved, lock-ownership precondition), domain events (§3.2).
- **Included:** Start, AcquireLock/ReleaseLock, SaveDraft, Approve, Reject, Assign, Reassign behaviours; 409 on invalid transitions.
- **Excluded:** persistence, HTTP, audit storage, `Escalated`/`Pending`/`InProgress` states.
- **Dependencies:** none (consumes extraction field contract from S-002R).
- **Target Components:** Domain layer.
- **Acceptance:** All four states and only the transitions in §6.3 exist; approve/reject from `NeedsReview` rejected; terminal states immutable; `OverallConfidence` in [0,1]; each behaviour raises its event; unit tests cover every transition and invariant.
- **Priority:** P0 · **Complexity:** M · **Risk:** M (invariants shared by all features)

### F-02 Review Summary Calculation
- **Purpose:** Compute workspace summary and persisted `IssueCount`/`OverallConfidence`.
- **Business Value:** Drives issue counts, confidence verification and queue sorting.
- **Scope:** §5 and §5.1/5.2: totalFields, validated/needsReview/missing/modified counts, `issueCount = needsReview + missing`, overall confidence rules (excludes Missing; reviewer-modified/confirmed counted as 1.0 at approval; 2 decimals; 0 when no values), computed on the effective (draft-overlaid) field set.
- **Excluded:** any new metric.
- **Dependencies:** F-01.
- **Components:** Domain service.
- **Acceptance:** counts always sum to `totalFields`; Modified fields do not count as issues; reverting restores prior status; confirming a NeedsReview field makes it Validated; issueCount is 0 when Approved.
- **Priority:** P0 · **Complexity:** L · **Risk:** M (rounding/edge rules)

### F-03 Review Persistence Foundation (in-memory first; EF Core/PostgreSQL deferred to WP-S004R-02R)
- **Purpose:** Store reviews and fields in tenant-isolated, queue-optimized form.
- **Scope:** `IReviewRepository`, `IReviewLockRepository`, `IReviewAuditRepository` contracts and thread-safe in-memory implementations covering `Review`, `ReviewField`, `ReviewReason`, `ReviewLock`, `ReviewAudit` responsibilities (§11); in-memory rowVersion conflict detection. Phase 2 (EF Core, PostgreSQL, migrations, indexes) is WP-S004R-02R.
- **Excluded:** document binaries and repository/processing-lifecycle data; EF Core, PostgreSQL, DbContext, migrations (Phase 2).
- **Dependencies:** F-01.
- **Components:** Repository contracts, `Infrastructure/Repositories/InMemory`.
- **Acceptance:** every query is tenant-filtered; cross-tenant id yields not-found; ReviewField mirrors the extraction field contract with no second model; `ReviewLock` unique per active review (process-local in Phase 1); `ReviewAudit` has no update/delete path; application depends only on contracts.
- **Priority:** P0 · **Complexity:** H · **Risk:** H (schema is a persistence contract; breaking migrations escalate)

### F-04 Review Creation
- **Purpose:** Create reviews from completed extraction results.
- **Scope:** Internal `CreateReviewCommand` on extraction-completed event (§9.2); creation rules 1–3 and precedence (§1.4); snapshot of original fields; `ReviewCreated` event/audit; one active review per extraction; re-extraction creates a new review.
- **Excluded:** external create endpoint (none in spec); straight-through-processing logic beyond "no reason → no review".
- **Dependencies:** F-01, F-02, F-03; `ExtractionCompletedEvent` (spec 1.6), `IExtractionSchemaService` (1.7), `ITenantReviewConfigurationProvider` (1.8). Decisions D1-D5 RESOLVED.
- **Components:** Application (event subscriber, `CreateReviewCommand` handler, reason evaluator, schema resolver adapter, threshold resolver adapter, duplicate active review guard, creation validation).
- **Acceptance:** no reason → no review; primary reason follows precedence; `ManualReviewRequired` primary only if sole; all reasons stored; duplicate event does not create a second active review; initial summary computed.
- **Priority:** P1 · **Complexity:** M · **Risk:** H (depends on extraction event/contract shape; confidence thresholds are tenant config)

### F-05 Authorization & Tenant Isolation
- **Purpose:** Enforce permissions and tenant scoping on every operation.
- **Scope:** Permissions `Review.Read`, `Review.Work`, `Review.Assign`, `Review.Manage`, `Review.ForceUnlock`, `Review.Audit.Read` (§10); tenant from token; 401/403/404 behaviour; target reviewer must hold Reviewer role (§2.7).
- **Excluded:** new roles, collaboration roles.
- **Dependencies:** platform AuthN/AuthZ.
- **Components:** API policies, handler guards.
- **Acceptance:** each endpoint enforces the permission listed; cross-tenant returns 404; handlers check tenant and permission before loading the aggregate.
- **Priority:** P0 · **Complexity:** M · **Risk:** H (security-critical)

### F-06 Review Queue
- **Purpose:** `GET /api/v1/reviews`, four queue views.
- **Scope:** §2.1, §7: paging, filters (`status[]`, `reason[]`, `assignedTo` incl. `me`, `search`, updated range), sort (`updatedAt`, `issueCount`, `confidence`, `documentName`, `priority`; default `createdAt` desc → priority → `reviewId`, D-S004R-05-Ordering-001), derived priority ordering (§1.4), item fields limited to reviewId, documentName, reviewReason, issueCount, confidence, reviewStatus, updatedAt (+ optional assignedTo/assignedToName/lockedBy).
- **Excluded:** extracted values, repository/processing fields, manual priority, SLA.
- **Dependencies:** F-03, F-04, F-05.
- **Components:** Query handler, read model, controller.
- **Acceptance:** each queue view returns only its status; pageSize 1–100 else 400; multiple reason values allowed; no repository-centric fields; derived priority = reason weight, then issueCount desc, then createdAt asc; P95 < 500 ms.
- **Priority:** P1 · **Complexity:** M · **Risk:** M

### F-07 Review Workspace
- **Purpose:** `GET /api/v1/reviews/{reviewId}/workspace`.
- **Scope:** §2.2: review metadata, reasons, status, lock info (`isOwnedByCaller`), summary, `viewer` block, `fields[]` in the existing extraction structure with draft overlay (`Modified`, source `Reviewer`), `ETag` = rowVersion; read-only (does not lock or start).
- **Excluded:** new field/bounding contracts; `boundingBoxReference`; document content (existing document API).
- **Dependencies:** F-02, F-03, F-05.
- **Components:** Query handler, controller.
- **Acceptance:** fields expose exactly the extraction properties incl. `locationMetadata` (PageNumber/X/Y/Width/Height); resumed review shows draft values; call has no side effects; ≤ 1 s for 500 fields; 404 for other tenants.
- **Priority:** P1 · **Complexity:** M · **Risk:** M

### F-08 Review Locking
- **Purpose:** Prevent concurrent modification.
- **Scope:** `POST /lock`, `POST /unlock` (§2.4, §4): atomic acquisition, renewal by owner, 15-minute default (tenant-configurable 5–60), expiry evaluated at read time, 423 with `lockedBy`/`expiresAt`, force unlock by `Review.ForceUnlock`, idempotent unlock (204), lock on `NeedsReview` starts review, lock on terminal → 409, resume behaviour (§4.5), optimistic concurrency via `rowVersion`.
- **Excluded:** background sweep as a correctness dependency (optional purge only).
- **Dependencies:** F-01, F-03, F-05, F-11 (audit).
- **Components:** Command handlers, lock persistence, controller.
- **Acceptance:** two simultaneous acquisitions: exactly one succeeds; expired lock acquirable by others and previous owner's write returns 423; unlock never changes status or discards draft; forced unlock audited with `forced=true`.
- **Priority:** P1 · **Complexity:** H · **Risk:** H (concurrency)

> WP-08R2 notes: event reliability (failed-publish record, consumer retry, dead letter) and the Phase 2 outbox path are fixed by D-S004R-08-04; WP-S004R-02R adds the outbox/dead-letter tables and WP-S004R-10 the transactional audit and background publisher.

> WP-07R notes: rowVersion, lock storage, duration clamping and domain event lifecycle are fixed by D-S004R-07-01 and D-S004R-07-02; F-09..F-11 must call the shared rowVersion guard and the event drain.

### F-09 Review Drafts
- **Purpose:** `POST /api/v1/reviews/{reviewId}/draft` (Save Draft).
- **Scope:** §2.3: partial `modifiedFields`, notes (≤ 2000) replace draft note, revert-to-original, no blocking validation, idempotent per `correlationId`, extends lock, implicit start `NeedsReview → InReview` (assigns caller if unassigned), `DraftData` only, `ReviewDraftSaved` + `FieldModified` events.
- **Dependencies:** F-01, F-02, F-08.
- **Components:** Command handler, controller.
- **Acceptance:** requires lock (else 423); stale `rowVersion` → 409; unknown `fieldId` → 422; terminal → 409; original extraction and `ApprovedData` untouched; summary in response; limits: ≤ 500 fields, unique fieldId, fieldValue ≤ 4000.
- **Priority:** P1 · **Complexity:** M · **Risk:** M

### F-10 Review Approval
- **Purpose:** `POST /api/v1/reviews/{reviewId}/approve`.
- **Scope:** §2.5: optional `modifiedFields` over draft, required-field and unresolved-field checks (422), `ApprovedData`, only from `InReview`, lock owned, lock released, `ReviewApproved` event for downstream consumers; summary issueCount 0.
- **Dependencies:** F-08, F-09.
- **Components:** Command handler, controller, event publication.
- **Acceptance:** from `NeedsReview` → 409; any `NeedsReview`/`Missing` field → 422 with per-field errors; confidence rule at approval applied; `ApprovedData` uses extraction field structure.
- **Priority:** P1 · **Complexity:** M · **Risk:** M

### F-11 Review Rejection
- **Purpose:** `POST /api/v1/reviews/{reviewId}/reject`.
- **Scope:** §2.6: required `reason` (≤ 100) and `notes` (≤ 2000), `requiresReExtraction` flag in `ReviewRejected`, draft retained, lock released, terminal.
- **Dependencies:** F-08.
- **Components:** Command handler, controller; asynchronous follow-up via job queue.
- **Acceptance:** only from `InReview`; lock owned; missing reason/notes → 400/422; event carries the flag; HTTP response does not wait for re-extraction.
- **Priority:** P1 · **Complexity:** L · **Risk:** L

### F-12 Review Assignment
- **Purpose:** `POST /assign`, `POST /reassign`.
- **Scope:** §2.7: assign when unassigned, reassign when assigned, in `NeedsReview`/`InReview`; no status change; reassigning a locked review needs `Review.Manage`, force-releases lock (`forced=true`), keeps draft; target must be tenant Reviewer (422); terminal → 409; implicit assignment on start when unassigned.
- **Dependencies:** F-01, F-05, F-08.
- **Components:** Command handlers, controller, user/role lookup.
- **Acceptance:** per rules; `ReviewAssigned`/`ReviewReassigned` audited with old/new assignee and reason.
- **Priority:** P2 · **Complexity:** M · **Risk:** M

### F-13 Review Audit
- **Purpose:** Immutable audit writing, query and export.
- **Scope:** §8: all 10 events (ReviewCreated, ReviewAssigned, ReviewReassigned, ReviewStarted, ReviewLocked, ReviewUnlocked, ReviewDraftSaved, FieldModified, ReviewApproved, ReviewRejected), same-transaction write, before/after per attribute, `fieldChanges[]` (fieldId, fieldName, before/after fieldValue, validationStatus, locationMetadata), one `FieldModified` per changed field sharing `correlationId`, revert recorded, HMAC integrity, 7-year retention, `GET /reviews/{reviewId}/audit` (paged, filters `eventType`, `fieldId`, ascending), CSV/JSON export, `Review.Audit.Read`.
- **Excluded:** compliance report generation (future).
- **Dependencies:** F-01, F-03; emission points live in F-04, F-08–F-12.
- **Components:** Event handlers/audit writer, query handler, controller.
- **Acceptance:** 100% of state-changing actions produce an entry; no update/delete path; replaying entries reconstructs a field's history.
- **Priority:** P1 (writer) / P2 (query, export) · **Complexity:** H · **Risk:** H

### F-14 Review Statistics
- **Purpose:** `GET /api/v1/reviews/stats`.
- **Scope:** §2.9, §7.3: `byStatus`, `byReason`, `averageReviewDurationSeconds`, `oldestNeedsReviewAt`.
- **Dependencies:** F-03, F-05.
- **Components:** Query handler, controller.
- **Acceptance:** tenant-scoped; counts match queue totals; serves tab badges.
- **Priority:** P2 · **Complexity:** L · **Risk:** L

### F-15 API Contracts, Error Handling & OpenAPI
- **Purpose:** Uniform DTOs, ProblemDetails and OpenAPI 3.1 readiness.
- **Scope:** §2.11: `application/problem+json` for 400/401/403/404/409/422/423/500 with `correlationId`, `errors[]`, extensions; operationIds = command/query names; shared components (`LocationMetadata`, `ExtractionField`, `ReviewSummary`, `ProblemDetails`, `ValidationError`); string enums; uuid/date-time formats; base64 `rowVersion`; validation constraints; unknown properties rejected on POST; idempotent `correlationId`.
- **Dependencies:** applied to F-06 – F-14.
- **Acceptance:** generated OpenAPI 3.1 validates without manual redesign; every documented error status reproducible by a test.
- **Priority:** P1 (conventions) / P2 (final document) · **Complexity:** M · **Risk:** M

### F-16 Hardening & NFRs
- **Purpose:** Meet §12 phase 4 and §13.
- **Scope:** queue indexing, load tests (1000+ concurrent users, P95 < 500 ms, P99 < 1000 ms), security review, dependency scan, structured logging/metrics/health, test coverage > 80%, error rate < 0.1%.
- **Dependencies:** all.
- **Acceptance:** targets measured, not asserted; no critical/high findings.
- **Priority:** P2 · **Complexity:** M · **Risk:** M

---

## 3. Dependency Graph

```text
F-01 Foundation ──► F-02 Summary
   │                    │
   ├──► F-03 Persistence ┤
   │         │           │
   │         ▼           ▼
   │      F-04 Creation  F-05 Authorization (parallel, platform)
   │         │
   │         ▼
   │      F-06 Queue ──► F-07 Workspace
   │                         │
   ├──► F-08 Locking ◄───────┘
   │         │
   │         ├──► F-09 Drafts ──► F-10 Approval
   │         ├──► F-11 Rejection
   │         └──► F-12 Assignment
   │
   └──► F-13 Audit writer (hooks into F-04, F-08..F-12) ──► Audit query/export
F-14 Statistics   (needs F-03, F-05)
F-15 Contracts    (applied progressively; final OpenAPI after F-14)
F-16 Hardening    (last)
```

Critical path: F-01 → F-03 → F-04 → F-06/F-07 → F-08 → F-09 → F-10.

---

## 4. DDD Analysis

| Element | Items (from spec) |
|---------|-------------------|
| **Aggregate** | `Review` (root). Owns workflow state, lock, draft, approved data, assignment. `ReviewWorkspace` aggregate is explicitly **removed** (§3.1). |
| **Entities** | `ReviewField` (per-field state within the aggregate), `ReviewLock` (≤ 1 per review), `ReviewAuditEntry` (append-only, outside aggregate consistency boundary but written in same transaction) |
| **Value Objects** | `ReviewStatus`, `ReviewReason` (primary + `Reasons[]`), `FieldValidationStatus`, `LocationMetadata` (PageNumber, X, Y, Width, Height), `ExtractionField` (reused, owned by S-002R), `ReviewSummary`, `FieldChange` (FieldId, FieldValue, LocationMetadata?), `ReviewDraftData`, `ReviewApprovedData`, `RowVersion`, `FieldChangeRecord` (before/after) |
| **Domain Events** | ReviewCreated, ReviewAssigned, ReviewReassigned, ReviewStarted, ReviewLocked, ReviewUnlocked, ReviewDraftSaved, FieldModified, ReviewApproved, ReviewRejected (external consumers: ReviewApproved, ReviewRejected) |
| **Repositories** | Review repository (tenant-scoped load/save with RowVersion); lock access via the Review aggregate (atomic conditional acquisition); audit store (append-only); queue/stats read models (query side) |
| **Domain Services** | Review reason evaluator + primary-reason precedence (§1.4); summary calculator (§5); queue priority ordering (§1.4); field-change diff (before/after) |
| **Application Services** | Command handlers, query handlers, extraction-completed event handler, audit event handlers, permission/tenant guard, downstream publisher (job queue) |
| **CQRS Commands** | CreateReviewCommand (internal), StartReviewCommand (implicit), AcquireReviewLockCommand, ReleaseReviewLockCommand, SaveReviewDraftCommand, ApproveReviewCommand, RejectReviewCommand, AssignReviewCommand, ReassignReviewCommand |
| **CQRS Queries** | GetReviewQueueQuery, GetReviewWorkspaceQuery, GetReviewAuditQuery, GetReviewStatsQuery |

---

## 5. Persistence Analysis

| Entity | Owner | Relationships | Responsibility |
|--------|-------|---------------|----------------|
| **Review** | Review aggregate root | 1—N ReviewField, 1—N ReviewReason, 0..1—1 ReviewLock, 1—N ReviewAudit (by id) | Tenant, document/extraction refs, ReviewStatus, primary reason, IssueCount, OverallConfidence, assignment, timeline, completion data, notes, RowVersion; no binaries or repository data |
| **ReviewField** | Review (child) | N—1 Review | Original snapshot, draft value, validationStatus, locationMetadata, source, confidence, approved value; mirrors extraction contract |
| **ReviewReason** | Review (child) | N—1 Review | All applicable reasons (filter/analytics) |
| **ReviewLock** | Review (child) | 0..1—1 Review (unique) | Owner, acquired, expires; atomic acquisition; expired rows ignored |
| **ReviewAudit** | Audit writer (separate lifecycle) | N—1 Review (reference only) | Append-only entries, field-level changes, context, HMAC; 7-year retention |

Cross-cutting: all rows carry TenantId; migrations versioned and reversible. No SQL or EF configuration is defined here.

---

## 6. API Inventory

| # | Method & Path | Operation (CQRS) | Feature | Permission | Success | Errors |
|---|---------------|------------------|---------|-----------|---------|--------|
| 1 | GET `/api/v1/reviews` | GetReviewQueueQuery | F-06 | Review.Read | 200 | 400,401,403 |
| 2 | GET `/api/v1/reviews/{reviewId}/workspace` | GetReviewWorkspaceQuery | F-07 | Review.Read | 200 | 401,403,404 |
| 3 | POST `/api/v1/reviews/{reviewId}/lock` | AcquireReviewLockCommand | F-08 | Review.Work | 200 | 401,403,404,409,423 |
| 4 | POST `/api/v1/reviews/{reviewId}/unlock` | ReleaseReviewLockCommand | F-08 | Review.Work / Review.ForceUnlock | 204 | 401,403,404,409,423 |
| 5 | POST `/api/v1/reviews/{reviewId}/draft` | SaveReviewDraftCommand | F-09 | Review.Work | 200 | 400,401,403,404,409,422,423 |
| 6 | POST `/api/v1/reviews/{reviewId}/approve` | ApproveReviewCommand | F-10 | Review.Work | 200 | 401,403,404,409,422,423 |
| 7 | POST `/api/v1/reviews/{reviewId}/reject` | RejectReviewCommand | F-11 | Review.Work | 200 | 401,403,404,409,422,423 |
| 8 | POST `/api/v1/reviews/{reviewId}/assign` | AssignReviewCommand | F-12 | Review.Assign | 200 | 400,401,403,404,409,422 |
| 9 | POST `/api/v1/reviews/{reviewId}/reassign` | ReassignReviewCommand | F-12 | Review.Assign (+Review.Manage if locked) | 200 | 400,401,403,404,409,422 |
| 10 | GET `/api/v1/reviews/{reviewId}/audit` | GetReviewAuditQuery | F-13 | Review.Audit.Read | 200 | 400,401,403,404 |
| 11 | GET `/api/v1/reviews/stats` | GetReviewStatsQuery | F-14 | Review.Read | 200 | 401,403 |
| – | Audit export (CSV/JSON) | part of §8.4 | F-13 | Review.Audit.Read | – | – |

Non-HTTP: extraction-completed subscription → CreateReviewCommand (F-04). Endpoints removed in v2.0 (`GET /reviews/{id}`, workspace/active, escalate, review-queue/*) must **not** be implemented (§2.10).

---

## 7. Work Package Breakdown

IDs use the `WP-S004R-NN` prefix to avoid collision with the platform WP-001..006 list. Each is independently implementable once its dependencies are merged; one task in flight at a time.

### WP-S004R-01 Review Domain Foundation (5–7 d)
- **Features:** F-01, F-02
- **Deliverables:** Review aggregate, enums, state machine, invariants, domain events, summary calculator.
- **Depends on:** none.
- **Done when:** domain unit tests cover all transitions, invariants and summary rules (§5, §6.3).

### WP-S004R-02 Review Persistence Foundation (3–5 d)
- **Features:** F-03
- **Deliverables:** three repository contracts; three in-memory repositories; lock and audit abstractions; tenant scoping; in-memory rowVersion; unit tests; DI registration.
- **Depends on:** 01.
- **Done when:** repository unit tests incl. tenant isolation, rowVersion conflict, one-winner lock race and lock expiry pass; no EF Core/PostgreSQL dependency.

### WP-S004R-02R Review Persistence Migration to EF Core/PostgreSQL (Post-MVP)
- **Depends on:** WP-S004R-02. **Deliverables:** ReviewDbContext, EF repositories, Npgsql, entity configurations, concurrency tokens, lock and audit tables, reversible migrations, Testcontainers PostgreSQL tests. Contracts, application and domain unchanged.

### WP-S004R-03 Authorization, Contracts & Error Handling (3–5 d)
- **Features:** F-05, F-15 (conventions)
- **Deliverables:** permission policies, tenant guard, shared DTO/enums/components (`LocationMetadata`, `ExtractionField` reuse, `ReviewSummary`), ProblemDetails mapping incl. 423, validation rules, correlationId handling.
- **Depends on:** 01.
- **Done when:** each error status maps to the documented ProblemDetails; permission matrix tests pass.

### WP-S004R-04 Review Creation (4–6 d)
- **Features:** F-04
- **Deliverables:** extraction-completed handler, CreateReviewCommand, reason evaluation and precedence, duplicate protection, ReviewCreated event.
- **Depends on:** 01, 02.
- **Done when:** creation-rule tests (no reason, precedence, sole ManualReviewRequired, duplicate event, re-extraction) pass.

### WP-S004R-05 Review Queue & Statistics (4–6 d)
- **Features:** F-06, F-14
- **Deliverables:** `GET /reviews`, `GET /reviews/stats`, queue read model, filters, sorting, derived priority.
- **Depends on:** 02, 03, 04.
- **Done when:** four views return correct statuses; response excludes repository fields; stats equal queue counts.

### WP-S004R-06 Review Workspace (4–6 d)
- **Features:** F-07
- **Deliverables:** `GET /reviews/{id}/workspace`, draft overlay, summary, viewer block, ETag.
- **Depends on:** 02, 03, 01 (summary).
- **Done when:** response matches §2.2 using extraction field structure; no side effects; 500-field timing ≤ 1 s.

### WP-S004R-07 Review Locking (4–6 d)
- **Features:** F-08
- **Deliverables:** lock/unlock endpoints and handlers, atomic acquisition, expiry, force unlock, implicit start, resume.
- **Depends on:** 02, 03, 06.
- **Done when:** concurrency tests (parallel acquire, expiry takeover, force unlock, unlock idempotency) pass.

### WP-S004R-08 Draft, Approve, Reject (7–10 d)
- **Features:** F-09, F-10, F-11
- **Deliverables:** three endpoints, field-change application, required-field validation, ApprovedData, reject with re-extraction flag, downstream event publication.
- **Depends on:** 07.
- **Done when:** transition tests (409/422/423), partial draft, revert, approval rule and reject rule cases pass.
- **Split option:** if it exceeds 10 days: 08a Draft, 08b Approve + Reject.

> WP-S004R-08R notes: decisions D-S004R-08-01 (Manage bypasses assignment only), D-S004R-08-02 (draft ETag), D-S004R-08-03 (event pipeline, replayable drain). F-12 must drain events through `ReviewEventDrain` and honour the same evaluation order.

### WP-S004R-09 Assignment (3–4 d)
- **Features:** F-12
- **Deliverables:** assign/reassign endpoints, reviewer role validation, force-release on locked reassign.
- **Depends on:** 07, 03.
- **Done when:** rules in §2.7 verified including 422 for non-reviewer and tenant mismatch.

### WP-S004R-10 Audit Trail (6–9 d)
- **Features:** F-13
- **Deliverables:** audit writer for all 10 events (retrofitted into WP 04, 07, 08, 09 emission points), field-level before/after, HMAC, immutability, `GET /audit`, export, retention config.
- **Depends on:** 02; emission verified after 04, 07, 08, 09.
- **Done when:** every state-changing action yields its entry in the same transaction; replay reconstructs field history; no update/delete path.
- **Note:** audit event handlers can be implemented early against domain events (WP 01), then verified end-to-end last.

### WP-S004R-11 OpenAPI & Hardening (4–6 d)
- **Features:** F-15 (final), F-16
- **Deliverables:** generated OpenAPI 3.1 document, indexes tuning, load/security tests, health/logging/metrics, dependency scan.
- **Depends on:** 05–10.
- **Done when:** §12 phase 4 criteria measured: P95 < 500 ms, no critical/high findings, OpenAPI validates.

Mapping to spec phases: Phase 1 = WP 01–06; Phase 2 = WP 07–08; Phase 3 = WP 09–10; Phase 4 = WP 11.

---

## 8. Implementation Order

| Order | Work Package | Can run in parallel with |
|-------|-------------|--------------------------|
| 1 | WP-S004R-01 Foundation | – |
| 2 | WP-S004R-02 Persistence | WP-03 |
| 2 | WP-S004R-03 Authorization & Contracts | WP-02 |
| 3 | WP-S004R-04 Creation | – |
| 4 | WP-S004R-05 Queue & Stats | WP-06 |
| 4 | WP-S004R-06 Workspace | WP-05 |
| 5 | WP-S004R-07 Locking | – |
| 6 | WP-S004R-08 Draft/Approve/Reject | WP-09 |
| 6 | WP-S004R-09 Assignment | WP-08 |
| 7 | WP-S004R-10 Audit Trail | – |
| 8 | WP-S004R-11 OpenAPI & Hardening | – |

(Parallel items only when different people/tasks are staffed; the harness itself keeps one task in flight.)

---

## 9. Risks & Assumptions

**Risks**
| # | Risk | Mitigation within spec |
|---|------|-----------------------|
| R1 | Extraction field contract (S-002R) differs from the eight listed properties or lacks a stable `fieldId` | Verify at WP-01 start; if different, escalate (do not create a second field model) |
| R2 | Extraction-completed event shape/threshold config | RESOLVED by decisions D1-D5 (spec 1.6-1.10) |
| R3 | Lock race conditions | Single atomic conditional write + `rowVersion`; concurrency tests (§4.3) |
| R4 | Audit in same transaction may hurt latency | Measure in WP-11; do not weaken audit (policy) |
| R5 | Schema/migration is a persistence contract | Review migrations; reversible; escalate breaking changes |
| R6 | Reason "required field"/validation rules originate outside this spec | Consume results from extraction/validation outputs; do not define rules here |
| R7 | WP-08 is the largest package | Split option provided |
| R8 | Audit HMAC key handling | Key externalized; never embedded in source |

**Assumptions (taken from the spec as stated)**
- A1 Review starts only through lock or first draft; there is no start endpoint (§9.2).
- A2 Document content is served by the existing document content API (§2.2).
- A3 Notification on assignment is an existing platform service (§13); no new notification feature is planned here.
- A4 Auto-assignment is not required; assignment is manual or implicit on start (§7.2).
- A5 Lock duration is tenant-configurable via existing configuration mechanisms (§4.1).
- A6 Audit export (CSV, JSON) is within V1 (§8.4) and planned in WP-10.

**Open items needing confirmation (not invented, flagged)**
- The spec uses the term "required field" for approval; where required-field metadata comes from (document type definition) is not specified here.
- Spec mentions both "ETag" and `rowVersion`; ETag is assumed to mirror `rowVersion` (§2.2) with no `If-Match` requirement stated.

---

## 10. Out-of-Scope Features (§14)

Not to be included in any V1 work package:
- Multi-reviewer collaboration / multi-reviewer workspaces
- Workspace participants and workspace roles
- Comments, mentions, workspace chat
- Shared review sessions
- Real-time collaborative editing and real-time sync (SignalR)
- Escalation workflow (`Escalated` state, `/escalate` endpoint)
- Manual priority overrides, SLA tiers, auto-assignment / skills routing, bottleneck analytics, `/review-queue/*` endpoints
- Compliance report generation beyond audit export
- Any `ReviewWorkspace` aggregate, `GET /reviews/{id}`, `GET /reviews/workspace/{id}/active`

Single-reviewer `notes` on draft/approve/reject are **in** scope; they are not comments.

---

## Traceability: Spec Objectives → Features

| Objective (§15) | Feature(s) |
|-----------------|-----------|
| Human Validation Center | F-07, F-01 |
| Needs Review / In Review / Approved / Rejected queues | F-06 |
| Review Reasons | F-04, F-06 |
| Validation Issues, Confidence Verification | F-02, F-07 |
| Highlight Navigation | F-07 (`locationMetadata`) |
| Save Draft / Approve / Reject | F-09 / F-10 / F-11 |
| Assignment | F-12 |
| Audit Trail | F-13 |
| Responsive Client Integration | F-06, F-07, F-15 |
| No Repository Duplication | F-06, F-07, F-03 |


## Review Creation Integration Graph (D1-D5)

```
ExtractionCompletedEvent   (producer: S-002R Document Processing)
            |
            v
Review Creation            (F-04; uses IExtractionSchemaService and ITenantReviewConfigurationProvider)
            |
            v
Review Queue               (F-06)
            |
            v
Review Workspace           (F-07)
            |
            v
Review Approval            (F-10; re-verifies required fields against the schema, spec 1.10)
```

**Ownership boundaries**
- Events: S-002R owns and publishes `ExtractionCompletedEvent`; the review module only consumes it. Review never creates extraction results.
- Schemas: S-002R owns document schemas and required/optional designation; review consumes `IExtractionSchemaService`.
- Thresholds: the tenant configuration provider owns threshold values; review consumes `ITenantReviewConfigurationProvider`.
- Manual review: determined only by the extraction pipeline.
- Persistence: review code depends on abstractions only. A later event bus changes the transport, not the contract.

## Stabilization Pack (WP-03R / WP-04R)
Authorization model is documented in spec 10.1 (six permissions, claim type `permission`, policy name = permission, placeholder identity grants all). Review route failures use ProblemDetails via `ReviewProblemDetailsMiddleware`. Event publication contract: spec 1.6.1. Placeholder dependencies (schema service, tenant thresholds, reviewer lookup) are reported by startup warnings and a Degraded readiness check (spec 1.12).

> WP-08R3 notes: failed-event retry worker, recording-failure rule and tenant-scoped failure stores are fixed by D-S004R-08-05; F-13 (audit/ops) and WP-S004R-02R replace them with the outbox publisher.
