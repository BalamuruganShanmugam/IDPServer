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
- **R5** A document without readable content fails after OCR and extraction with the reason code `NoExtractableContent` (`failureReasonCode` in the metadata). The text says what was found: the document is empty, no readable text or meaningful content, the image has no readable content, or all pages are blank. Such a document is not processed again; the person uploads a new file.
- **R6** Before OCR the file itself is checked. A PDF must start with `%PDF-` and have `%%EOF` near its end; a PNG or JPEG must start with the signature of its type; an empty file is refused. Otherwise the document fails with the reason code `InvalidOrCorruptedDocument` and the text "Invalid or Corrupted Document", no OCR or extraction runs, and it is not processed again. Other file types are not checked.

- **R5** Two other logs are separate: the signed review audit (SV-REVIEW section 11), which this history reads, and the admin audit (SV-AUTH section 4), which it does not.
- **R6** New events need a constant and a catalogue entry (label, category) in `HistoryEventTypes`. AI, reprocess, re-match, auto approval and export events are already there. History export is limited to administrators in practice (SG-14).

## Acceptance Criteria

- `GET /api/v1/documents/{id}/history` returns `OccurredAt DESC` ordered entries with `Category` and `metadata` for the caller's tenant.
- Review history endpoint delegates to the canonical document history query without duplicating audit logic.
- A blank PDF or image ends as Failed with its specific text, the code `NoExtractableContent` and `canReprocess = false`.
- Backfill is idempotent and preserves original `OccurredAt` timestamps.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-14 | TASK-0002 | ADO 273473 | feature | Migrated to leaf-v3 with numbered requirements, acceptance criteria, and implementation log | All |
| 2026-12-15 | TASK-0005 | IDP-5 | feature | Review lock sessions, heartbeat, 30 s expiry/inactivity job, release returns review to Needs Review; lock audit metadata gains sessionId, lockGeneration, takenOverFrom, release reason | Audit events |
| 2026-12-17 | BUG-0023 | AB#572008 | bugfix | Restored empty-content failure check after extraction (`FindEmptyContent`) and PDF/image fallback guard (`BuildFallbackExtraction`), and updated `NoExtractableContent` text to "No readable text detected". | R4, Implementation Log |
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | Relation to the other logs and rule for new events added. Checked against the code at 6f0fd84. Tests NOT RUN | R5, R6 |
| 2026-12-23 | 0001 | 0001 | bugfix | Documents that fail as blank keep their specific text and carry the reason code again (R5) | R5, Acceptance Criteria |
| 2026-12-23 | 0001 | 0001 | bugfix | The file check at the start of processing (IDP-273473) is described; the upload tests send real PDF files instead of text named .pdf, and wait longer for the first PDF of a run | R6 |
| 2026-12-30 | T-901 | not assigned | change | TIFF, BMP and GIF are no longer supported, so their signatures are not checked | R6 |
