# Canonical Document History (server)

Spec format: leaf-v3
Specification ID: S-HIST
Domain: audit-history
Repository: server
Work item: IDP-273473
Status: IMPLEMENTED

One canonical history source (`DocumentContext.AuditTrail` + Review audit) exposed via `GET /api/v1/documents/{id}/history` and shared by Repository and Review.

## Requirements

- **R1** Single history source combining `DocumentContext.AuditTrail` and Review audit records, ordered `OccurredAt DESC`.
- **R2** `Category` and structured `metadata` fields included on history entries, with server-side filtering and tenant-safe queries (`TenantGuard.EnsureTenant`).
- **R3** Central `HistoryEventTypes` catalogue; review history endpoint delegates to the canonical document history query.
- **R4** `ReviewCompleted` and granular failure events with error metadata; consistency validator (warnings only); idempotent backfill preserving original timestamps; per-document review lookup; exports include metadata.

## Acceptance Criteria

- `GET /api/v1/documents/{id}/history` returns `OccurredAt DESC` ordered entries with `Category` and `metadata` for the caller's tenant.
- Review history endpoint delegates to the canonical document history query without duplicating audit logic.
- Backfill is idempotent and preserves original `OccurredAt` timestamps.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 with numbered requirements, acceptance criteria, and implementation log | All |
| 2026-12-15 | TASK-0005 | IDP-5 | feature | Review lock sessions, heartbeat, 30 s expiry/inactivity job, release returns review to Needs Review; lock audit metadata gains sessionId, lockGeneration, takenOverFrom, release reason | Audit events |
| 2026-12-17 | BUG-0023 | AB#572008 | bugfix | Restored empty-content failure check after extraction (`FindEmptyContent`) and PDF/image fallback guard (`BuildFallbackExtraction`), and updated `NoExtractableContent` text to "No readable text detected". | R4, Implementation Log |
