# S-009A Phase 2 Validation
# Foundation Validation

Specification:

../../integration/S-009A-Integration-Runtime-Export-Framework-v2.md

---

# OBJECTIVE

Validate Epics 1-2 implementation.

Validation only.

Do not implement code.

---

# VERIFY

## ExportStatus

Verify implementation contains:

```csharp
Pending
Queued
Exporting
Exported
Failed
FailedPermanent
```

---

## ExportJob

Verify:

```text
Id
DocumentId
SchemaId
ExportMappingId
ExportMappingVersion
DestinationId
CorrelationId
Status
Attempts
PayloadSnapshot
PayloadHash
```

Verify CorrelationId exists in ExportJob.

---

## Existing ReviewCompleted Event

Verify:

```text
Existing ReviewCompleted event reused
No new ReviewCompletedDomainEvent type created
Existing review event pipeline extended
Published when document becomes Completed
```

---

## CreateExportJobHandler

Verify:

```text
Mapping Resolution

Destination Resolution

ExportJob Creation

FailedPermanent Handling
```

---

## Data Ownership Rules

Verify:

```text
Completed
+
FailedPermanent
```

is supported.

---

## CorrelationId

Verify propagation starts at:

```text
Existing ReviewCompleted Event
```

---

# BUILD VALIDATION

Execute:

```bash
dotnet build
```

---

# TEST VALIDATION

Execute:

```bash
dotnet test
```

---

# OUTPUT

Provide:

## Spec Coverage

## Missing Items

## Build Result

## Test Result

## Code Quality Assessment

## Approved For Phase 3

YES / NO
---

# PERSISTENCE & SCOPE VERIFICATION

Verify:

- Repository interfaces and InMemory repository implementations exist for ExportJob
- No EF Core packages or usings introduced
- No DbContext introduced
- No migrations introduced
- No TenantId or tenant-specific export logic (single tenant)

---

# VALIDATION RULES

- Do not modify source code.
- Run `dotnet build`.
- Run `dotnet test`.
- Return `APPROVED` or `NOT APPROVED` with supporting findings.
