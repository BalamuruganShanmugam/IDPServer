# AUTONOMOUS IMPLEMENTATION MODE

Specification:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Review previous phases before implementation.

---

# IMPLEMENTATION SCOPE

EPIC-3 Export Mapping Runtime

EPIC-4 Connector Runtime

Only implement these epics.

---

# TASK-005 Export Mapping Resolver

Create:

```csharp
IExportMappingResolver
```

Implement:

- Active Mapping Resolution
- Version Resolution
- Validation
- Blocking Error Detection
- Warning Detection

Blocking:

```text
Required Destination Field Missing

Destination Missing

Invalid Transformation

Unsupported Transform (MappingValidationFailure)
```

Warnings:

```text
Optional Field Missing

Unused Field Mapping
```

---

# TRANSFORM SCOPE

Supported:

- Direct Mapping
- Default Value Assignment
- Required Field Validation

Unsupported:

- Lookup Transform
- Custom Transform
- Advanced Conditional Expressions

Any unsupported transform must generate:

```text
MappingValidationFailure
```

Consume existing MappingDefinition structures unchanged.

---

# TASK-006 Payload Builder

Create:

```csharp
IPayloadBuilder
```

Implement:

- Field Mapping
- Transformations (supported scope only, see Transform Scope)
- Default Values
- Payload Snapshot Generation
- PayloadHash Generation

Rule:

```text
PayloadSnapshot = Final outbound payload
```

not extraction data.

---

# TASK-007 Connector Framework

Create:

```csharp
IDestinationConnector
```

Methods:

```csharp
ValidateConfiguration()

BuildRequest()

Execute()

ParseResponse()
```

---

# TASK-008 REST Connector

Implement:

```text
POST

PUT

Bearer Authentication

Basic Authentication

Headers

JSON Payload
```

Handle:

```text
200
201
400
401
403
404
429
500
Timeout
```

---

# REQUIRED RULES

Implement:

- CorrelationId propagation
- PayloadSnapshot persistence
- MappingVersion persistence
- Idempotency support

---

# VALIDATION

Build.

Run tests.

Fix all failures.

---

# OUTPUT

Provide:

- Runtime Components Created
- Connector Components Created
- Files Modified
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
