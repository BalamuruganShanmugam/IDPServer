# S-009A Phase 4 Validation
# Execution Validation

Specification:

../../integration/S-009A-Integration-Runtime-Export-Framework-v2.md

---

# OBJECTIVE

Validate Delivery Execution, Scheduler and Retry Framework.

Validation only.

---

# VERIFY

## DeliveryRecord

Verify entity exists with CorrelationId, and an InMemory repository implementation.

---

## DeliveryAttempt

Verify:

```text
RequestPayload

ResponsePayload

ResponseCode

FailureReason

CorrelationId
```

stored.

---

## Scheduler

Verify:

```text
30-second polling
```

implemented.

---

## Scheduler Locking

Verify:

```text
No duplicate execution.
```

---

## Recovery Logic

Verify:

```text
Exporting > 15 Minutes
 ↓
Queued
```

---

## Retry Engine

Verify:

```text
Maximum Attempts = 3
Attempt 1 is the initial execution; Attempts 2 and 3 are retries
Failed (AttemptNumber < 3) -> Queued
```

implemented, and that no "Maximum Retries = 3" semantics are used.

---

## FailedPermanent

Verify:

```text
Maximum Attempts (3) reached
(Attempt 1 -> Attempt 2 -> Attempt 3 -> FailedPermanent)
```

---

## Manual Retry

Verify:

```http
POST /api/v1/exports/{id}/retry
```

implemented.

---

## Idempotency

Verify:

```text
Exported jobs cannot re-execute.
```

---

## CorrelationId

Verify CorrelationId exists in ExportJob, DeliveryRecord and DeliveryAttempt and propagates through the runtime workflow.

---

## Persistence

Verify InMemory repositories exist; no EF Core, DbContext or migrations; no TenantId.

---

# BUILD

```bash
dotnet build
```

---

# TEST

```bash
dotnet test
```

---

# OUTPUT

Provide:

## Scheduler Compliance

## Retry Compliance

## Idempotency Compliance

## State Machine Compliance

## Build Result

## Test Result

## Approved For Phase 5

YES / NO

---

# VALIDATION RULES

- Do not modify source code.
- Run `dotnet build`.
- Run `dotnet test`.
- Return `APPROVED` or `NOT APPROVED` with supporting findings.
