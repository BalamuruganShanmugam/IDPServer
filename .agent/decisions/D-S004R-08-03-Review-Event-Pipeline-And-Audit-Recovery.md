# D-S004R-08-03 — Review event pipeline and audit-failure recovery

Status: APPROVED (WP-S004R-08R, gate findings R1, R2, R5, R6). Spec: §2.6, §9.2. Extends D-S004R-07-02.

## Event consumption (R1)
- `ReviewApproved` / `ReviewRejected` are published to `InMemoryReviewEventPublisher` (bounded channel, **capacity 1024**, `FullMode=Wait`).
- Back-pressure: when full, `PublishAsync` waits for the consumer; no event is dropped; the caller's cancellation token is honoured. In the drain the publish happens after the audit write, so a wait delays the handler, not the audit.
- `ReviewEventConsumerHostedService` reads the channel (`IReviewEventSource`) and calls `ReviewEventProcessor` in a DI scope. A failing event is logged and skipped so it cannot stall the stream. Shutdown cancels the read cleanly.
- `ReviewRejected{RequiresReExtraction=true}` -> a `DocumentProcessingJob` for the review's document is saved and its id placed on `IBackgroundJobQueue` (asynchronous; never executed inline). `ReviewApproved` is consumed and logged (extension point; no downstream processor exists yet).
- Phase 1 limits: in-process only; events not yet consumed are lost on process exit. Phase 2 outbox (D-S004R-07-02) removes this.

## Audit-failure recovery (R2): replayable drain
State is saved before audit. The drain now audits event by event and removes each event from the aggregate once its audit entry is stored (`Review.AcknowledgeDomainEvent`). If an audit write fails, the state change stays persisted and the unaudited events stay on the aggregate. Every mutating handler (draft, approve, reject, lock, unlock) first drains pending events, then checks the correlation id, then rowVersion. A retry with the same `correlationId` therefore completes the audit, finds the audited event and returns the prior result; rowVersion is not evaluated for a replay, so there is no 409. Each event is audited and published once.
Limitation: recovery relies on the aggregate instance (in-memory Phase 1). Phase 2 outbox in the same transaction supersedes it.

## Mandatory drain (R5)
`ReviewLockService` requires `ReviewEventDrain`; lock and unlock events can no longer silently skip audit.

## Required fields (R6)
`Review.Approve` is the single owner of required-field evaluation and throws `ReviewDomainException` (Validation) with `UnresolvedFields` (name, hasValue). `ReviewProblemMapper` maps it to 422 with per-field `MissingRequiredField` errors. The handler no longer evaluates required fields.
