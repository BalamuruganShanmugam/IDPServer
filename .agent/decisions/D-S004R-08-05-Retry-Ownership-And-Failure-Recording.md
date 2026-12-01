# D-S004R-08-05 — Retry ownership, failure-recording strategy and tenant-scoped support queries

Status: APPROVED. Spec: S-004R §4.4.2, §9.2. Extends D-S004R-08-04. Package: WP-S004R-08R3.

## 1. Retry ownership
Failed publications (audited, then publish failed) are owned by `ReviewFailedEventRetryHostedService`. It sweeps `IReviewFailedEventStore` every `ReviewEventRetryOptions.RetrySweepIntervalSeconds` (default 30; first sweep runs at start) and calls `ReviewFailedEventRetrier`.

| Outcome of a sweep for a pending record | State |
|---|---|
| Publish succeeds | `Republished` (completed, never retried again) |
| Publish fails, attempts < `MaxRetryCount` (default 5, counting the first failed publish) | stays `PendingRetry`, `Attempts++` |
| Publish fails, attempts reach `MaxRetryCount` | `DeadLettered` + `ReviewDeadLetter` reason `PublishRetriesExhausted` |
| Record flagged non-transient (policy `IsTransient` false at record time) | `DeadLettered` immediately, reason `PublishPermanentFailure`, no publish attempt |

Options: `Enabled` (default true; false makes the worker a no-op), `RetrySweepIntervalSeconds`, `MaxRetryCount`. The worker survives a failing sweep (logged, next interval) and stops promptly on host shutdown. Consumer-side retries (D-S004R-08-04) are separate and unchanged; the consumer additionally dead-letters an event interrupted by shutdown (reason `ShutdownInterrupted`) so an in-flight event is not lost with the in-memory channel.

## 2. Failure-recording strategy (publish fails AND recording the failure fails)
Option A (fail the request) is chosen over Option B (log and continue).
- Reason: the event is audited and acknowledged but neither delivered nor recoverable from any store; continuing would claim success for work that can no longer be guaranteed. The audit entry remains, so an operator can reconcile.
- Behaviour: `ReviewEventDrain` logs one Critical entry and throws `ReviewEventRecordingException` (inner = recording failure) whose message and log carry event type, review id, tenant id, correlation id, publish error and recording error. The API maps it to a 500; the client may retry with the same correlation id.
- Known limit: on that retry the event is already acknowledged and will not be republished (Phase 1). This is why the exception message and log are the evidence for manual reconciliation. Phase 2 removes the case: the outbox row is written in the same transaction as the aggregate, so there is no separate recording step.

## 3. Tenant-scoped support queries
`IReviewFailedEventStore.GetFailedEventsAsync(tenantId, reviewId?)` and `IReviewDeadLetterStore.GetDeadLettersAsync(tenantId, reviewId?)` require a tenant; `Guid.Empty` throws; results are filtered by the event's `TenantId`; a review id from another tenant returns nothing. The unscoped `ListAllAsync` / `ListAsync` were removed. `ListRetryableAsync` stays unscoped by design: it is the system worker's scan, is not for operator tooling, and is documented as such on the interface.

## 4. Phase 2 alignment
The hosted worker maps to the outbox publisher/retry scheduler; `FailedEventRecord` state maps to outbox columns; dead letters map to the `ReviewEventDeadLetter` table with a `(TenantId, ReviewId)` index (WP-S004R-02R, WP-S004R-10).

## Tests
ReviewWp08R3ReliabilityCompletionTests: HostedServiceRetriesFailedEvent, HostedServiceMovesToDeadLetter, HostedServiceMovesPermanentFailureToDeadLetterWithoutRetry, HostedServiceRespectsRetryInterval, HostedServiceDisabled_DoesNotRetry, HostedServiceStopsCleanly, RecordAsyncFailureFailsRequest, RecordAsyncFailureProducesEvidence, PermanentPublishFailure_Is_Recorded_As_NonTransient, CancellationDuringRetryDelay_*, HostedServiceStopsDuringBackoff_And_NoLeakedTasks, RetryWorker_Cancelled_While_Waiting_*, TenantIsolationFailedEvents, TenantIsolationDeadLetters, CrossTenantQueryDenied.
