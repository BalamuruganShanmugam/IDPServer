# D-S004R-08-04 — Event reliability (Phase 1) and enterprise outbox strategy (Phase 2)

Status: APPROVED. Spec: S-004R §9.2, §11. Extends D-S004R-07-02 and D-S004R-08-03. Package: WP-S004R-08R2.

## 1. Current architecture (Phase 1, in memory)
Handler -> aggregate raises events -> save -> `ReviewEventDrain` (per event: audit append -> acknowledge -> publish if Approved/Rejected)
-> bounded channel (1024, Wait) -> `ReviewEventConsumerHostedService` -> `ReviewEventProcessor` (re-extraction job + queue).

### Failure handling
| Failure | Behaviour | Evidence |
|---|---|---|
| Audit append fails | Event stays on the aggregate; operation fails; a retry (same correlationId) resumes without repeating audited events | D-S004R-08-03 |
| Publish fails after audit | Event is already audited and acknowledged. The drain records a `FailedEventRecord` (event, correlationId, error, error type, timestamp, attempts, state `PendingRetry`) in `IReviewFailedEventStore`, logs, and the request succeeds. `ReviewFailedEventRetrier.RetryAsync` republishes; state becomes `Republished`. Without a store configured the exception propagates (never silent). | tests PublishFailsAfterAuditWrite, FailedEventRecorded, PublishRetryEligibility |
| Consumer fails (transient) | `IReviewEventRetryPolicy`: max 3 attempts, delay base x 2^(n-1), base 1 s (1 s, 2 s). | RetryExecuted, RetryEventuallySucceeds |
| Consumer fails (permanent: ArgumentException, NotSupported, NotImplemented, InvalidCast, ReviewDomainException) | No retry; dead-lettered with reason `PermanentFailure`. | Permanent_Failure_Is_Dead_Lettered_Without_Retry |
| Retries exhausted | Dead-lettered with reason `RetriesExhausted`, attempts, last error, event. | RetryExhausted, RetryExhaustionMovesToDeadLetter |
| Dead letter | `IReviewDeadLetterStore` (query by review). Observable and traceable. | DeadLetterQueryable |

Known Phase 1 limits (accepted): stores and channel are in memory (lost on restart); `ReviewFailedEventRetrier` is not scheduled automatically (invoked on demand / by a later scheduler); no dead-letter replay UI.

## 2. Future architecture (Phase 2, WP-S004R-02R + WP-S004R-10)
```
Review aggregate -> Unit of Work (one transaction: aggregate + ReviewAudit + ReviewOutbox rows)
  -> Outbox table -> Background publisher (polls, locks rows, FOR UPDATE SKIP LOCKED)
  -> Retry (attempt count, NextAttemptAtUtc, same backoff policy) -> Dead letter table
```
- `ReviewOutbox(Id, TenantId, ReviewId, EventType, Payload jsonb, CorrelationId, CreatedAtUtc, ProcessedAtUtc, Attempts, NextAttemptAtUtc, Status, LastError)`; index `(Status, NextAttemptAtUtc)`.
- `ReviewEventDeadLetter(Id, OutboxId, TenantId, ReviewId, EventType, Payload, Reason, Attempts, LastError, DeadLetteredAtUtc)`; index `(TenantId, ReviewId)`.
- Delivery is at-least-once; consumers are idempotent by event id (outbox Id). `FailedEventRecord` maps onto an outbox row in `Failed`/`Pending` status; `ReviewDeadLetter` maps onto the dead-letter table.

## 3. Migration requirements
1. Add outbox and dead-letter entities/migrations in WP-S004R-02R (reversible).
2. Drain writes aggregate, audit and outbox rows in one transaction; the publish step moves out of the request path into the background publisher.
3. Replace `InMemoryReviewFailedEventStore` / `InMemoryReviewDeadLetterStore` with EF implementations behind the same interfaces (no Application change).
4. Schedule retries from `NextAttemptAtUtc` using `IReviewEventRetryPolicy`; add metrics (pending, failed, dead-lettered) and health check.
5. WP-S004R-10 audit reads from the audit table written in the same transaction (no separate audit-then-publish window).
6. Idempotency by correlation id moves to a unique index `(TenantId, ReviewId, CorrelationId, EventType)`.
7. Operational: dead-letter inspection/replay endpoint or tool; alert on dead-letter growth.
