# D-S004R-08-01 — Review.Manage assignment bypass

Status: APPROVED. Spec: S-004R §4.4, §2.3, §2.5, §2.6, §10. Resolves WP-S004R-08 gate finding R7 (first part).

## Decision
`Review.Manage` bypasses **assignment ownership** (and only that) for lock acquisition, save draft, approve and reject. It does not bypass the lock.

| Question | Answer |
|---|---|
| Can Review.Manage bypass assignment? | Yes. A non-assignee with Manage is not refused with 403. |
| Approve assigned work? | Yes, if the caller owns the unexpired lock and the review is InReview. |
| Reject assigned work? | Yes, same conditions. |
| Save draft on assigned work? | Yes, same conditions (lock owner; implicit start from NeedsReview). |
| Does Manage bypass the lock? | No. Another user's unexpired lock still yields 423; no lock yields 423. |
| Does Manage bypass state or rowVersion? | No. Terminal state and stale rowVersion remain 409. |

## Evaluation order (unchanged, §4.3/§4.4)
state (409) -> assignment ownership (403, skipped with Manage) -> lock (423) -> rowVersion (409) -> content (422).
Without Manage: assignee only (or unassigned review) may proceed; others get 403, never 423.

## Implementation
`Review.EnsureCanWrite(..., canManage)`; handlers pass `caller.Permissions.Contains(Review.Manage)` from the controller. Tests: ReviewWp08RTests.Approve_And_Reject_By_NonAssignee_Without_Manage_Are_Forbidden_With_Manage_Allowed, ReviewAggregateTests (SaveDraft 403/423).
