# Reviews

Spec format: leaf-v3
Specification ID: SV-REVIEW
Domain: review-experience
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

Review aggregate, lock, draft, decision, assignment and audit. Client: S-004R in bold-idp. The long design document is `openspec/architecture/review-experience/S-004R-Enterprise-Review-Experience.md`; where it differs, this leaf describes the code.

Code: `src/BoldIdp.Domain/Reviews/Review.cs`, `src/BoldIdp.Application/Reviews/`, `ReviewsController`.

## 1. Endpoints

| Method and path (under `/reviews`) | Permission |
|---|---|
| GET ``, `/stats`, `/{id}/workspace` | `Review.Read` |
| POST `/{id}/validate`, `/lock`, `/lock/heartbeat`, `/unlock`, `/draft`, `/approve`, `/reject` | `Review.Work` |
| POST `/{id}/assign`, `/reassign` | `Review.Assign` |
| GET `/{id}/audit`, `/history`, `/audit/export` | `Review.Audit.Read` |

There is no `GET /reviews/reviewers`; the client calls it (SG-15).

Request bodies refuse unknown properties (400). `rowVersion` is required on draft, approve, reject, assign and reassign.

## 2. States

`NeedsReview -> InReview -> Approved | Rejected`, and either open state `-> Superseded` when the schema changed or the document is reprocessed. Releasing or losing the lock returns InReview to NeedsReview. Draft and assignment survive.

Order of checks on a write: state (409), assignee (403, unless `Review.Manage`), lock (423), then content (422). `rowVersion` is checked before all of them (409).

## 3. Creation

`ReviewRecordService` creates at most one open review per document; a unique index guards it across servers. The pipeline always asks for a review unless auto approval applied (SV-PIPELINE section 6).

Reasons, first one is primary: classification uncertain, missing required field, validation error, low confidence, manual review required.

| Threshold | Value |
|---|---|
| Field marked Needs Review | the schema's threshold, else 90 |
| Low-confidence reason: field, classification, overall | 80, 80, 85 |
| Table | weakest row: 0.6 x lowest cell + 0.4 x average |

The last two rows are defaults for every tenant and cannot be configured. A required field without a value becomes an empty Missing field for the reviewer to fill, also per table row.

## 4. Which fields count

- The schema package in force now is used, not the one from creation. Disabled and archived packages still serve their documents; the pinned copy is the last resort.
- Only fields placed on the schema are shown and counted (`ReviewScope`). Others stay in the audit.
- When several values land on one single-value field, `BestValue` picks one: has a value, parses as the type, highest confidence, earliest. The others are never shown, checked or exported.

### Values filled by AI

- A value AI filled in (`source: AI`) starts as Needs Review whatever its confidence. It stays so until a person confirms, corrects or clears it, so it blocks approval by the rule of section 7. This also holds for reviews that were already open.
- A document with a value from AI is never approved automatically.
- `filledByAi` in the workspace answer is true for such a value, also after it was confirmed. A value the reviewer changed is the reviewer's.
- The audit says who confirmed (`FieldValidated`) or changed (`FieldCorrected`) each value.

## 5. Lock

| Setting (`Review:Lock`) | Default |
|---|---|
| `LeaseSeconds`, `HeartbeatSeconds` | 90, 30 |
| `InactivityWarningSeconds`, `InactivityTimeoutSeconds` | 900, 1200 |
| `AllowLegacyLockCalls` | true: calls without a session id work by user |

- Each grant gives a new `sessionId` and a higher `lockGeneration`. Renewal needs the same session.
- A heartbeat does not change `rowVersion`; every other successful write does. A heartbeat that meets a concurrent save by another server is tried again (3 attempts in all) before it answers 409.
- Someone else's lock can be released only with `Review.ForceUnlock`. Reassigning a locked review needs `Review.Manage` and ends the lock.
- 423 carries `lockedBy`, `lockedByName`, `expiresAt`, `reason`.
- The inactivity limit used by draft, approve and reject is the built-in 20 minutes, not the configured one (SG-16).

## 6. Draft

- `action: Validate` confirms the current value and refuses an empty one. `Correct` needs a value; an empty string clears the field. Without an action, the original value means confirmed or reverted, any other value means corrected.
- Limits: 500 fields, 50 row operations, 4,000 characters per value, 2,000 for notes.
- Row operations pin cells to their row number; a new row gets the highest number plus one.
- `notes` is replaced on every save, so a save without notes clears them.
- The answer includes the approval verdict (`canApprove`, blockers), by the same rule as approve.

## 7. Approve and reject

Approve needs InReview, the lock, and:
1. no visible field in NeedsReview, and every required field resolved, else 422 `code: ReviewIncomplete` with `blockers`;
2. no failing Error rule, else 422 `code: ValidationRulesFailed` with `ruleIssues`, unless `overrideReason` is sent by a caller with `Review.Override`.

Warnings never block.

Reject needs `reason` (100 characters) and `notes` (2,000), both required. The client sends no notes, so every reject from it is refused with 400 (SG-01). `requiresReExtraction: true` queues a full run.

A repeated request with the same `correlationId`, user and action returns the first result instead of 409.

## 8. After a decision

Order: save the aggregate, sign and store the audit entry, update the document, acknowledge, publish. If the audit write fails the request fails and the next write retries it.

- Approve writes the approved values back to the document and moves it to Completed. Reject moves it to Rejected.
- `ReviewCompleted` creates the exports (SV-EXPORT). `ReviewSuperseded` queues the reprocess.
- Delivery to consumers: 3 attempts, then the dead-letter store. A failed publish is retried every 30 s, 5 times. With a database the events are an outbox.

## 9. Assignment

Assign works on an unassigned review, reassign on an assigned one, otherwise 409. The assignee must have `Review.Work` for the schema, else 400. An id that matches no user is accepted, because the reviewer lookup is a placeholder that says yes (SG-17). Opening a review does not assign it.

## 10. Queue

Default statuses are NeedsReview and InReview. Filters: `status`, `reason`, `assignedTo` (id or `me`), `search`, `updatedFrom`, `updatedTo`. Sort: `updatedAt`, `issueCount`, `confidence`, `documentName`, `priority`; default newest first. Page size at most 100. Limited to the caller's schemas.

## 11. Audit

Entries are append-only and signed with HMAC (`Audit:Integrity`; when no key is configured, a key derived from `Integrations:SecretEncryptionKey`). The time of an entry is signed and stored in microseconds, which every supported database keeps; older entries, signed with one more decimal, still verify after PostgreSQL dropped it. Exporting a trail with an invalid entry fails with 500. Keep retired keys, or old entries no longer verify. Retention: `Audit:Retention:RetentionYears` (7).

## 12. Legacy review API

`/documents/{id}/review` with `/fields`, `/save`, `/approve`, `/reject` is the older API. No client screen uses its write calls.

- `/approve` approves the document's open review with the same command as `POST /reviews/{id}/approve`: the same permission, `rowVersion`, lock, unresolved fields, rules and export. It takes `comments`, `rowVersion`, `overrideReason`, `correlationId`, `sessionId` and `lockGeneration`; changed values are saved with the draft first. Without an open review it answers 409.
- `/fields`, `/save` and `/reject` still work on the document only (SG-18).

## Acceptance Criteria

- AC-1 Two reviewers can never hold the lock at once.
- AC-2 What the draft answer calls approvable is accepted by approve, apart from failing rules.
- AC-3 Every decision has a signed audit entry.

Tests: `Review*ApiTests`, `RuleBasedApprovalApiTests`, `ValidationReviewRoutingTests` in `tests/BoldIdp.IntegrationTests/`; review tests in `tests/BoldIdp.UnitTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-23 | 0001 | 0001 | feature | Values filled by AI need a person before approval, also in open reviews; no automatic approval with them; `filledByAi`; the older approve address uses the normal approval. `AiValueConfirmationTests`, `AiValueConfirmationApiTests`, `OlderApproveAddressTests`, `AutoApprovalEvaluatorTests` | 4, 12 |
| 2026-12-24 | not assigned | not assigned | feature | Audit key derived from `Integrations:SecretEncryptionKey` when no audit key is configured; configured keys unchanged. `AuditIntegrityDerivedKeyTests`, `EncryptionKeyStartupTests` | 11 |
| 2026-12-28 | TBD | not assigned | bugfix | Heartbeat retries on a concurrent save, as acquire does. Build and tests NOT RUN | Locking |
| 2026-12-29 | TBD | not assigned | bugfix | `POST /documents/{id}/review/fields`, `/save` and `/reject` answer 423 while another user holds the review lock (`OlderApproveAddressTests`). Build and tests NOT RUN | Locking |
| 2026-12-31 | T-005 | not assigned | bugfix | Exporting the history of a review works on PostgreSQL (SG-30), also for entries saved before. `AuditIntegrityTests`; checked with a database written by the old server on PostgreSQL and SQL Server | 11 |
| 2026-12-31 | T-008 | not assigned | bugfix | SG-29: `POST /reviews/{id}/validate` told a user limited to some schemas which rules a review of another schema breaks. It now answers 404. `DocumentScopeApiTests`, rule in `SecurityRulesTests` | Permissions |
