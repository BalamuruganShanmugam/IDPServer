# AUTONOMOUS IMPLEMENTATION MODE

Specification:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Read specification completely before making changes.

Review Phase1 Discovery findings before implementation.

---

# IMPLEMENTATION SCOPE

EPIC-1 Export Runtime Foundation

EPIC-2 Review Completion Integration

Only implement these epics.

---

# TASK-001 Export Status Model

Implement:

```csharp
ExportStatus
{
    Pending,
    Queued,
    Exporting,
    Exported,
    Failed,
    FailedPermanent
}
```

Requirements:

- Serialization support
- Persistence support (InMemory repositories)
- State transition compatibility

---

# TASK-002 ExportJob Aggregate

Implement complete aggregate.

Fields:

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
CreatedBy
CreatedOn
UpdatedOn
LastAttemptOn
```

Implement:

- Aggregate
- Repository interface
- InMemory repository implementation
- Tests

No Entity Configuration, DbContext or Migration.

---

# TASK-003 Reuse Existing ReviewCompleted Event

Reuse the existing ReviewCompleted event. Do not create a new ReviewCompletedDomainEvent. Extend the existing review event pipeline.

Locate current approval workflow.

When:

```text
InReview
 ↓
Completed
```

Ensure the existing event is published (extend the pipeline with an export subscriber):

```csharp
ReviewCompleted (existing)
```

---

# TASK-004 CreateExportJobHandler

Implement:

```text
Resolve Mapping

Resolve Destination

Generate Payload Snapshot

Create ExportJob
```

Failure Cases:

```text
Mapping Missing

Destination Missing

Configuration Invalid
```

Must:

```text
Create ExportJob

Status = FailedPermanent
```

No silent failure.

---

# VALIDATION

Execute:

```text
Build Solution

Run Existing Tests

Run New Tests
```

Fix all failures.

---

# OUTPUT

Provide:

- Files Created
- Files Modified
- Domain Changes
- Build Result
- Test Result
- Issues Remaining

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
