# AUTONOMOUS IMPLEMENTATION MODE

Specification:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Review previous phase changes.

---

# IMPLEMENTATION SCOPE

EPIC-5 Delivery Execution

EPIC-6 Scheduler Runtime

EPIC-7 Retry Framework

Only implement these epics.

---

# TASK-009 DeliveryRecord

Implement (CorrelationId required; repository interface + InMemory implementation):

```text
Id
ExportJobId
DestinationId
Attempt
Status
FailureCode
ErrorMessage
CorrelationId
Duration
```

---

# TASK-010 DeliveryAttempt

Implement:

```text
AttemptNumber

RequestPayload

ResponsePayload

ResponseCode

FailureReason

Duration

CorrelationId
```

Store every delivery attempt.

Never overwrite history.

---

# TASK-011 Export Scheduler

Implement Hosted Service.

Polling:

```text
30 seconds
```

Flow:

```text
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Execute
```

Requirements:

```text
Locking

Concurrency Protection

Idempotency
```

---

# TASK-012 Scheduler Recovery

Rule:

```text
Exporting > 15 minutes
```

Reset:

```text
Queued
```

---

# TASK-013 Retry Engine

Rule:

```text
Maximum Attempts = 3

Attempt 1 = initial execution
Attempts 2 and 3 = retries
```

Flow:

```text
Attempt 1 Failed
 ↓
Queued
 ↓
Attempt 2 Failed
 ↓
Queued
 ↓
Attempt 3 Failed
```

Then:

```text
FailedPermanent
```

---

# TASK-014 Manual Retry

Implement:

```http
POST /api/v1/exports/{id}/retry
```

Allowed:

```text
FailedPermanent only
```

Transition:

```text
FailedPermanent
 ↓
Queued
```

Events:

```text
ExportManualRetryRequested

ExportManualRetryStarted
```

---

# REQUIRED RULES

Implement:

- Status Ownership
- Export State Machine
- FailedPermanent
- Scheduler Recovery
- Automatic Retry
- Manual Retry

---

# VALIDATION

Build.

Run scheduler tests.

Run retry tests.

Fix all failures.

---

# OUTPUT

Provide:

- Scheduler Components
- Retry Components
- Delivery Components
- Build Result
- Test Result

---

# ALIGNMENT RULES (S-009A v1.2)

- Reuse the existing ReviewCompleted event. Do NOT create a new ReviewCompletedDomainEvent. Extend the existing review event pipeline.
- Sprint 1 follows the existing repository architecture: implement repository interfaces and InMemory repository implementations.
- Do NOT introduce Entity Framework Core, DbContext, database migrations, a SQL Server provider or a PostgreSQL provider.
- Sprint 1 is single tenant. Do NOT implement TenantId, tenant-aware export isolation or tenant-specific queries.
- Existing MappingDefinition contracts must remain unchanged. No schema package serialization changes. Export Runtime consumes existing MappingDefinition structures.
- Retry semantics: Maximum Attempts = 3 (Attempt 1 = initial execution, Attempts 2 and 3 = retries). Attempt 1 -> Attempt 2 -> Attempt 3 -> FailedPermanent.

---

# EXECUTION RULES

- Do not implement functionality outside the phase scope.
- Build before completion.
- Run tests before completion.
- Fix all build and test failures before reporting completion.

Provide:

- Files Created
- Files Modified
- Build Result
- Test Result
- Open Issues

STOP.
