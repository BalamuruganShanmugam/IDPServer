# Decisions Required

Use this file to record items that need explicit human approval before implementation.

## Open decision categories

- authentication provider selection
- SSO and MFA policy requirements
- tenant isolation strategy
- API versioning policy
- data retention and archival policy
- audit retention and export policy
- workflow ownership and approval routing rules
- integration protocol and connector policy
- AI/model invocation policy
- observability and logging retention policy
- public contract and backward compatibility policy

## Decision template

- Decision ID:
- Topic:
- Options considered:
- Recommendation:
- Risk if delayed:
- Owner:
- Status:

---

## D-S004R-02-01 — Persistence stack for Review (blocks WP-S004R-02)

- Decision ID: D-S004R-02-01
- Topic: EF Core / provider / migration approach for the Review aggregate (WP-S004R-02, T-02.*)
- Findings:
  1. The repository has no EF Core, no DbContext, no provider package and no migrations. All persistence is in-memory (`BoldIdp.Infrastructure/Repositories/InMemory`). `Infrastructure-Architecture.md` §3.1 says PostgreSQL "later", and persistence "optional or mocked" for the POC.
  2. Backlog T-02.* (entity configurations, unique lock row, atomic conditional acquisition, indexes, reversible migration, "migration up/down run", concurrency token) assumes a relational store with EF Core. No document selects the provider (PostgreSQL vs SQL Server vs SQLite for tests).
  3. `Review` has a private constructor and private setters and no rehydration entry point. Aggregate rehydration (focus area 7) needs either a domain factory (domain change) or EF backing-field/constructor binding. Choosing this is a design decision.
  4. `ReviewAudit` (ST-02.4) has no domain type. The audit record shape is defined in spec §8 but no entity exists; whether it is a persistence-only entity or a domain concept is undecided.
  5. RowVersion strategy depends on the provider (PostgreSQL `xmin` vs SQL Server `rowversion`); the domain exposes `byte[] RowVersion`.
- Options considered:
  A. EF Core + Npgsql (PostgreSQL), `xmin` concurrency token; tests via Testcontainers or a local Postgres. Matches the infrastructure doc; adds Docker/Postgres to test infrastructure.
  B. EF Core + Npgsql for production and SQLite for tests. Fast tests, but SQLite does not replicate `xmin`, filtered indexes or concurrent-insert semantics, so lock and RowVersion tests would not prove the real behaviour.
  C. EF Core + SQL Server. Contradicts the infrastructure doc.
- Recommendation: Option A. Rehydration through EF binding to the existing private members, plus a `Review.Rehydrate(...)` factory only if EF binding is not enough (needs approval, as it touches the domain). `ReviewAudit` as an append-only persistence entity whose shape follows spec §8. Do WP-S004R-01R first so persistence is built on final event payloads.
- Questions for the owner:
  1. Approve option A (PostgreSQL / Npgsql / EF Core) and the new package references?
  2. Can the test environment run PostgreSQL (container or service)?
  3. Approve a `Review.Rehydrate` domain factory (or EF binding only)?
  4. Is ReviewAudit persistence-only?
- Risk if delayed: WP-S004R-02 blocks WP-04..11.
- Owner: TBD
- Status: CLOSED — superseded by the in-memory-first persistence amendment (Phase 1 WP-S004R-02 in-memory; EF Core/PostgreSQL deferred to WP-S004R-02R). Remaining questions apply to WP-02R.

- Update (WP-S004R-02 execution attempt): Stop condition hit. D-S004R-02-01 is still OPEN, so no EF Core/provider/migrations were added. WP-S004R-01R is also not delivered: `ReviewEvents.cs` still has the pre-remediation payloads (e.g. `ReviewCreated` has no summary, `ReviewLocked` has no `Renewed`). Persistence work (T-02.*) has not started. Resume once questions 1-4 are answered and 01R is merged.


## D-S004R-04-01 — Extraction event, schema service, thresholds, manual review, schema lifecycle (D1-D5)
- Status: CLOSED — RESOLVED. Recorded in S-004R spec sections 1.6 (event), 1.7 (schema service), 1.8 (tenant thresholds), 1.9 (manual review signaling) and 1.10 (schema evaluation lifecycle). T-04.0 is complete; WP-S004R-04 is unblocked.
- Clarification: schema verification at approval applies to Approve (required-field gate). Reject keeps spec 2.6 behavior (no required-field gate).

## D-S004R-03R-01 — Review permission set (requested vs specified)
- Context: the stabilization request listed Review.Read, Review.Queue.Read, Review.View, Review.Assign, Review.Approve, Review.Reject. Spec section 10 defines six permissions (Read, Work, Assign, Manage, ForceUnlock, Audit.Read) and Work covers approve/reject.
- Action taken: kept the six spec permissions; spec 10.1 documents the model. No new permissions were added.
- Question for the owner: if finer-grained permissions are wanted, that is a spec change to section 10 and ReviewEndpointPermissions.
- Status: OPEN (non-blocking)

## D-S004R-05-Ordering-001 — Default queue ordering
- Context: spec 2.1 said the default was `updatedAt desc`; spec 7.2 said Approved/Rejected use `updatedAt desc` and NeedsReview/InReview use derived priority.
- Decision: one default for all views: `createdAt` desc, then derived priority (reason weight, issueCount desc), then `reviewId` asc. Explicit `sortBy` replaces the first two keys; `reviewId` asc always breaks ties. Priority-first is requested with `sortBy=priority`.
- Recorded in: spec 2.1 and 7.2; backlog T-05.1.3/T-05.2.1; feature decomposition F-06.
- Status: CLOSED — Approved

## D-S004R-05R-01 — Identity and shared resolver
- Decision: user ids are guids; the placeholder identity now defaults to a guid; `IReviewPrincipalResolver` is the only claim reader for review controllers; non-guid subject on a user-acting operation is 401. Spec 10.2.
- Status: CLOSED — Approved

## D-S004R-05R-02 — Queue and statistics assumptions
- Decision: reason counting, null average, duration formula, 403 without tenant, inclusive range end, binding errors, expired locks recorded in spec 7.4.
- Status: CLOSED — Approved

## D-S004R-06-01 — Workspace assumptions (coordinate unit, names, pageCount, content type)
- Decision: see `.agent/decisions/D-S004R-06-01.md`.
- Status: PENDING_OWNER_CONFIRMATION

## D-S004R-07-01 — Locking and concurrency (rowVersion, lock storage, clamping, lock repository)
- Decision: see `.agent/decisions/D-S004R-07-01-Locking-Concurrency.md`.
- Status: CLOSED — Approved

## D-S004R-07-02 — Domain event lifecycle
- Decision: see `.agent/decisions/D-S004R-07-02-Domain-Event-Lifecycle.md`.
- Status: CLOSED — Approved

## D-S004R-08-01 — Review.Manage assignment bypass
- Decision: see `.agent/decisions/D-S004R-08-01-Review-Manage-Assignment-Bypass.md`.
- Status: CLOSED — Approved

## D-S004R-08-02 — Draft ETag header
- Decision: see `.agent/decisions/D-S004R-08-02-Draft-ETag-Header.md`.
- Status: CLOSED — Approved

## D-S004R-08-03 — Review event pipeline and audit-failure recovery
- Decision: see `.agent/decisions/D-S004R-08-03-Review-Event-Pipeline-And-Audit-Recovery.md`.
- Status: CLOSED — Approved


## D-S004R-08-04 — Event reliability (failed publish record, consumer retry, dead letter) and Phase 2 outbox strategy
- Decision: see `.agent/decisions/D-S004R-08-04-Event-Reliability-And-Outbox.md`.
- Status: CLOSED — Approved

## D-S004R-08-05 — Retry ownership, failure-recording strategy and tenant-scoped support queries
- Decision: see `.agent/decisions/D-S004R-08-05-Retry-Ownership-And-Failure-Recording.md`.
- Status: CLOSED — Approved
