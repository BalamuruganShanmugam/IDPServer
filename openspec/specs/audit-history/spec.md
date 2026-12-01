# Canonical document history (S-XXXP)
One history source (DocumentContext.AuditTrail + Review audit) exposed via the existing GET documents/{id}/history. Adds Category, metadata, server-side filters, ordering OccurredAt DESC, tenant-safe, shared by Repository and Review.

## S-XXXR hardening
Central HistoryEventTypes catalogue; review history endpoint delegates to the canonical document history query; ReviewCompleted + granular failure events with error metadata; consistency validator (warnings only); backfill uses original timestamps and is idempotent; per-document review lookup; exports include metadata.
