# D-S004R-07-02 — Domain event lifecycle

Status: APPROVED. Spec: S-004R §3.2, §8, §9, §11. Unblocks WP-S004R-08 / WP-S004R-10.

## Rule
1. The `Review` aggregate raises events (`DomainEvents`).
2. The repository saves the aggregate.
3. The repository (or the handler's save boundary) extracts the events, clears them from the aggregate (`ClearDomainEvents`) and forwards them.
4. Events are forwarded to the audit pipeline, then to the event dispatcher / outbox adapter, depending on the phase.

Events must never be processed twice, remain on the aggregate after persistence, or disappear without an audit record.

## Phase 1 (in-memory)
Aggregate → `IReviewRepository` save → extract events → write `IReviewAuditRepository` → clear events. Save and audit append are one logical step; if the audit write fails the events are NOT cleared and the save is reported as failed.

## Phase 2 (EF Core / PostgreSQL)
Aggregate → Unit of Work → outbox rows in the same transaction → audit store → event publisher reads the outbox. Delivery is at-least-once; consumers are idempotent by event id.

## Current state (honest)
As of WP-07R this lifecycle is **documented, not yet implemented**: the in-memory repository still stores the aggregate by reference and events accumulate. Lock/queue/workspace reads do not depend on it. Implementation belongs to WP-S004R-08 (first auditable mutations) and WP-S004R-10 (audit); the backlog items are added there.

## Responsibilities
- Aggregate: raises events, owns invariants. Does not know audit.
- Handler: loads, calls aggregate, saves once per command (one save = one drain).
- Repository: persists and drains. Audit repository: append-only.
- Tenant isolation: audit entries carry the aggregate's tenant id.
