# D-1067820 — V1 always-review workflow, approval blocking and single confidence model

Status: IMPLEMENTED in PR for task 1067820. Specs updated: S-004R §1.3, §1.4, §1.5, §2.2, §2.3, §2.5, §2.6, §5.2; S005R spec (pipeline order, D5); IDP_Specification_Server.MD (workflow diagram).

## Decisions
| Topic | Decision |
|---|---|
| Straight-through processing | Not in V1. `BackgroundDocumentProcessor` always requests a review (`forceReview = true`); the document moves `Processing -> ReviewRequired`. The pipeline never assigns `Ready`. |
| Ready status | Kept in the enum, DTOs, counts and transition table for existing data. No new document reaches it. Existing `Ready` documents are not migrated. |
| Approval blocking | A field still `NeedsReview` blocks approval (422, field list) whether required or optional. Optional `Missing` fields do not block. Enforced in `Review.FindUnresolvedRequiredFields`. |
| Field review state | Derived `reviewState` on workspace fields (AutoAccepted, NeedsReview, Validated, Corrected). No new column; reviewer, time, before and after stay in the `FieldModified` audit event. |
| Classification confidence | The review workspace returns `classificationConfidence` (0-100) read from the document record. |
| Confidence model | One `ConfidenceCalculator` (Domain): business fields with a value only, 0-1 and 0-100 inputs normalized, system/placeholder fields excluded, no hard-coded fallback. Used by Documents mapping, review summary, queue and extraction summary. |
| Draft confidence | Reviewer-edited or confirmed fields are 1.0 from draft save, so draft summary equals approved summary. |
| Approve/reject response | Additive optional `documentStatus`. On approval the approved fields are written back to the document's stored extraction. |

## Compatibility
All changes to response DTOs are additive. Behavioural changes: every processed document needs review; approvals with `NeedsReview` fields now return 422; Documents-page confidence values change to the shared model.

## Tests
ConfidenceCalculatorTests, FieldReviewStateTests, ReviewAggregateTests (blocking), DocumentLifecycleSyncTests, ReviewWp08Tests.
