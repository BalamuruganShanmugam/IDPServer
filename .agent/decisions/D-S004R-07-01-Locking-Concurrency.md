# D-S004R-07-01 — Locking and concurrency decisions

Status: APPROVED (all four decisions)
Spec: S-004R §4.1, §4.1.1, §4.2, §4.3, §11. Package: WP-S004R-07 / 07R.

## 1. rowVersion strategy — APPROVED
- **Phase 1 (current):** `Review.RowVersion` is an 8-byte in-memory counter incremented on every raised domain event (`Review.Raise`). Every successful mutation raises an event, so the value changes with it. Used for concurrency tracking, change detection (workspace `ETag`) and audit correlation.
- **Limitation:** the counter is not persisted. It restarts for a re-created aggregate and is not shared across instances. Acceptable for in-memory Phase 1 only.
- **Phase 2 (WP-S004R-02R):** the canonical mechanism is an EF Core concurrency token (database-managed version, PostgreSQL `xmin`/row-version column). The Application contract is unchanged: `rowVersion` stays an opaque base64 string and `ETag` its transport form.
- **Rule for new mutations:** a mutation that raises no event would not change `rowVersion`. Any new aggregate mutation MUST raise an event (verified by the WP-08 regression test, see R-3).

## 2. Lock storage location — APPROVED
The lock is stored on the `Review` aggregate (`Review.Lock`), the only place lock invariants (owner, expiry, assignment, terminal state) are enforced together. A dedicated persistence model (a `ReviewLock` table with a unique constraint per review, spec §11) is allowed in Phase 2 without changing application contracts.

## 3. Duration clamping — APPROVED
`ReviewLockOptions.Duration` = configured minutes clamped to **min 5, max 60, default 15** (spec §4.1). Out-of-range configuration is silently clamped (2 s or 1 minute gives 5 minutes; 48 h gives 60 minutes). Reason: a mis-set value must never produce an unusable (instant) or effectively permanent lock. Callers cannot request a duration (no API input), so clamping only affects configuration. Per-tenant configuration is not wired (no tenant configuration source yet); the setting is global.

## 4. IReviewLockRepository — RETAIN
`IReviewLockRepository` (+ in-memory implementation) is kept, currently unused by the handlers. Reasons: Phase 2 EF Core/PostgreSQL and distributed locking implementations, horizontal-scaling readiness, contract stability (named in spec §11). Constraint: until it is wired in Phase 2, `Review.Lock` is the single source of truth; nothing may read or write both.

## 5. Per-review gate (WP-07R)
`ReviewLockService` serializes operations per review with a reference-counted semaphore removed when its last user leaves, so the process-wide map no longer grows. Still process-local (Phase 1); Phase 2 relies on `rowVersion` + the unique lock constraint.
