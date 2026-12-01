# D-1067820-C — V1 review completion workflow (approve / reject)

Status: IMPLEMENTED in PR for task 1067820. Spec: S-004R §1.5, §2.1, §2.5, §2.6, §8.2, §8.3.

## Decision
Review Workflow owns review, validation, correction, approval, rejection and completion. It does not own export queue, processing, delivery, retry or connectors (future S-009 Integration Runtime).

| Topic | Decision |
|---|---|
| Approve | `ReviewRequired -> InReview -> Completed`. Blocked (422, `code=ReviewIncomplete`, field list) while any field is `NeedsReview`. Status code stays 422 (existing contract) rather than a new 400. |
| Reject | `ReviewRequired -> InReview -> Rejected`. Reason and notes required. Ends review; never raises `ReviewCompleted`. |
| Extension point | New domain event `ReviewCompleted` (reviewId, documentId, reviewer, time) raised on approval before `ReviewApproved`. No handler is registered. It is audited as a `ReviewCompleted` entry (`decision=Approved`). |
| Rejection audit | Unchanged: the drain still writes a `ReviewCompleted` entry with `decision=Rejected` before `ReviewRejected`. |
| Queue | Default `GET /reviews` returns only `NeedsReview` and `InReview`. `status=Approved|Rejected` still works. Stats count all statuses. |
| Responses | Approve and reject responses add optional `documentId` (with `documentStatus`). |
| Not done | No export records, jobs, delivery, connectors or external calls. |

## Compatibility
Additive DTO members. Behaviour change: clients that listed finished reviews by omitting `status` must now pass `status=Approved` / `Rejected`. Legacy `/documents/{id}/review/approve|reject` is unchanged.
