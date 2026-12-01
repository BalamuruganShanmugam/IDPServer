# AUTONOMOUS IMPLEMENTATION MODE

Specification:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Review all previous phases before implementation.

---

# IMPLEMENTATION SCOPE

EPIC-8 Audit Integration

EPIC-9 API Layer

EPIC-10 Monitoring

Only implement these epics.

---

# TASK-015 Audit Integration

Implement audit events:

```text
ExportQueued

ExportStarted

ExportSucceeded

ExportFailed

ExportMarkedPermanentFailure

ExportManualRetryRequested

ExportManualRetryStarted
```

Integrate into:

```text
Document History

Audit History

Export History
```

---

# TASK-016 Export APIs

Implement:

```http
GET  /api/v1/exports

GET  /api/v1/exports/{id}

GET  /api/v1/exports/{id}/history

GET  /api/v1/exports/{id}/attempts

GET  /api/v1/documents/{id}/export-status

POST /api/v1/exports/{id}/retry
```

Follow existing API conventions.

Reuse:

```text
Result Wrappers

Error Handling

Pagination

Filters
```

if already present.

---

# TASK-017 ConnectorHealth

Implement:

```text
Healthy

Warning

Offline
```

---

# TASK-018 Monitoring

Track:

```text
Export Count

Retry Count

Failure Count

Success Count

Average Duration

Last Success

Last Failure
```

---

# FINAL VALIDATION

Execute:

```text
Full Build

Unit Tests

Integration Tests

InMemory Persistence Validation (no EF Core, DbContext or migrations)

API Validation

Audit Validation
```

Fix all failures.

---

# FINAL REPORT

Provide:

## Architecture Summary

## Files Created

## Files Modified

## Repository Changes (InMemory)

## APIs Added

## Audit Changes

## Monitoring Changes

## Acceptance Criteria Coverage

## Build Status

## Test Status

## Remaining Risks

## Sprint 2 Recommendations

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
