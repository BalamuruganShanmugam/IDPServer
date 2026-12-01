# S-009A Phase 5 Validation
# APIs, Audit & Monitoring Validation

Specification:

../../integration/S-009A-Integration-Runtime-Export-Framework-v2.md

---

# OBJECTIVE

Validate APIs, Audit and Monitoring.

Validation only.

---

# VERIFY

## Export APIs

Verify:

```http
GET /api/v1/exports

GET /api/v1/exports/{id}

GET /api/v1/exports/{id}/history

GET /api/v1/exports/{id}/attempts

GET /api/v1/documents/{id}/export-status

POST /api/v1/exports/{id}/retry
```

implemented.

---

## Audit Events

Verify:

```text
ExportQueued

ExportStarted

ExportSucceeded

ExportFailed

ExportMarkedPermanentFailure

ExportManualRetryRequested

ExportManualRetryStarted
```

implemented.

---

## History Integration

Verify:

```text
Document History

Export History

Audit History
```

integration.

---

## Monitoring

Verify:

```text
ConnectorHealth
```

implemented.

---

Verify metrics:

```text
Export Count

Success Count

Failure Count

Retry Count

Average Duration
```

implemented.

---

## CorrelationId

Verify CorrelationId exists in ExportJob, DeliveryRecord and DeliveryAttempt and propagates through the full runtime workflow, audit events and API responses.

---

## Persistence & Scope

Verify InMemory repositories exist; no EF Core, DbContext or migrations introduced; single tenant (no TenantId); retry semantics use Maximum Attempts = 3.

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

## API Coverage

## Audit Coverage

## Monitoring Coverage

## Build Result

## Test Result

## Production Readiness

Approved For Final Validation:

YES / NO

---

# VALIDATION RULES

- Do not modify source code.
- Run `dotnet build`.
- Run `dotnet test`.
- Return `APPROVED` or `NOT APPROVED` with supporting findings.
