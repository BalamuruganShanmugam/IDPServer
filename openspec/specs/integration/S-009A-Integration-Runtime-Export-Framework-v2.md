# S-009A Integration Runtime & Export Framework Specification
## Bold IDP - Server-Side Enterprise Integration Runtime

---

# Specification Metadata

| Property | Value |
|-----------|---------|
| Specification ID | S-009A |
| Domain | Integration Runtime & Export Framework |
| Repository | Server |
| Status | IMPLEMENTATION READY |
| Version | 1.2 |
| Depends On | S-004 Review Workflow, S-009 Integrations |
| Scope | Post-Review Processing, Export Runtime, Delivery Framework |
| Architecture Type | Enterprise IDP Integration Runtime |


Version 1.2 Notes
Version 1.2 aligns the specification with the current Bold IDP repository implementation following Architecture Discovery (Phase 1).

Major updates:

Reuse existing ReviewCompleted domain event.
Align with current InMemory repository architecture.
Remove Sprint 1 database migration assumptions.
Clarify retry semantics.
Clarify Mapping Snapshot implementation strategy.
Restrict Sprint 1 transform support.

---

# 1. Executive Summary

## Current State

Bold IDP currently supports:

```text
Upload
 ↓
Classification
 ↓
Extraction
 ↓
Validation
 ↓
ReviewRequired
 ↓
InReview
 ↓
Completed
```

Once a document reaches:

```text
Completed
```

processing stops.

There is currently:

- No export execution
- No export queue
- No destination runtime
- No delivery tracking
- No retry mechanism
- No monitoring framework

---

## Business Problem

A reviewed and completed document has limited business value until validated data reaches destination systems.

Examples:

```text
SAP
Dynamics 365
Salesforce
SQL Database
SharePoint
Custom APIs
ERP Systems
```

Current workflow terminates before integration begins.

---

# Enterprise Competitor Comparison

## Rossum

```text
Review
 ↓
Approved
 ↓
Export Queue
 ↓
ERP
 ↓
Archive
```

---

## ABBYY Vantage

```text
Verification
 ↓
Output Connector
 ↓
Business System
```

---

## UiPath Document Understanding

```text
Validation Station
 ↓
Export Activity
 ↓
Business System
```

---

## Hyperscience

```text
Human Review
 ↓
Workflow Runtime
 ↓
Enterprise Applications
```

---

## Azure AI Document Intelligence

```text
Validation
 ↓
Logic Apps
 ↓
Business Automation
```

---

# Vision

Transform Bold IDP from:

```text
Document Processing Platform
```

to:

```text
Enterprise Document Processing Platform
+
Enterprise Integration Platform
```

---

# 2. Target Architecture

## Current Workflow

```text
Upload
 ↓
Processing
 ↓
Review
 ↓
Completed
```

---

## Target Workflow

```text
Upload
 ↓
Processing
 ↓
Review
 ↓
Completed
 ↓
ReviewCompleted Domain Event
 ↓
Export Job Creation
 ↓
Export Queue
 ↓
Destination Resolution
 ↓
Payload Generation
 ↓
Delivery Execution
 ↓
Export Success / Failure
```

---

# 3. Design Principles

## DR-1 Separation of Concerns

### Review Module Owns

```text
Classification
Extraction
Validation
Review
Approval
Rejection
Completion
```

Terminates at:

```text
Completed
```

---

### Integration Runtime Owns

```text
Export Mapping
Destination Resolution
Payload Building
Connector Execution
Delivery
Retry
Monitoring
Audit
```

Begins at:

```text
Completed
```

---

## DR-2 Async Processing

Review completion must never wait on:

```text
SAP
REST APIs
Databases
SharePoint
ERP Systems
```

Document review and integration runtime remain independent.

---

## DR-3 Extensible Connector Architecture

New connectors must not require changes to:

```text
Review Workflow

Document Lifecycle

Schema Engine
```

---

## DR-4 Enterprise Auditing

All delivery operations must be auditable.

---

# 4. Export Runtime Framework

## Purpose

Represent export operations independently of review processing.

---

# Export Lifecycle

```text
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Exported
```

or

```text
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Failed
```

or

```text
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Failed
 ↓
Retry
 ↓
FailedPermanent
```

---

## Export Status Enum

```csharp
public enum ExportStatus
{
    Pending,
    Queued,
    Exporting,
    Exported,
    Failed,
    FailedPermanent
}
```

---

## ExportJob Aggregate

```text
Id

DocumentId

SchemaId

ExportMappingId

ExportMappingVersion

DestinationId

Status

Attempts

PayloadSnapshot

PayloadHash

CorrelationId

CreatedBy

CreatedOn

UpdatedOn

LastAttemptOn
```

---

# 5. Review Completion Trigger

## Current Problem

Completed documents generate no downstream work.

---

## Solution

When document transitions to:

```text
Completed
```

publish:

```csharp
ReviewCompleted
```

---
### Sprint 1 Implementation Note

Bold IDP already contains an existing ReviewCompleted domain event.

Sprint 1 shall reuse this event rather than introducing a new ReviewCompleted type.

Export Runtime integrates with the existing review-event pipeline.

---

## Event Handler

```csharp
CreateExportJobHandler
```

Responsibilities:

```text
Resolve Mapping

Resolve Destination

Create ExportJob

Create Initial Audit Event

Set Export Status = Pending
```

---

## Result

```text
Completed
 ↓
ExportJob Created
 ↓
Pending Export
```

---

# 6. Export Mapping Runtime

## Purpose

Transform document fields into destination payloads.

---

# Mapping Flow

```text
Schema
 ↓
Active Export Mapping
 ↓
Destination
 ↓
Payload
```

---

## Required Service

```csharp
IExportMappingResolver
```

---

## Responsibilities

### Resolve Active Mapping

Input:

```text
Schema
```

Output:

```text
Active Export Mapping
```

---

### Validate Mapping

Validation Types:

#### Blocking Errors

```text
Required Destination Field Missing

Destination Unavailable

Invalid Transformation
```

Export prohibited.

---

#### Warnings

```text
Optional Field Missing

Unused Source Field

Unused Destination Field
```

Export permitted.

---

### Build Payload

Input:

```text
Document
Extraction Results
Export Mapping
```

Output:

```json
{
  "invoiceNo":"INV-1001",
  "supplier":"Contoso",
  "amount":1000
}
```
---
### Sprint 1 Transform Support

Supported:

```text
Direct Mapping

Default Value Assignment

Required Field Validation
```

Unsupported:

```text
Lookup Transform

Custom Transform

Advanced Conditional Expressions
```

Unsupported transforms shall produce:

```text
MappingValidationFailure
```

and prevent export execution.
---

### Sprint 1 Mapping Compatibility Constraint

Current schema package contracts must remain backward compatible.

The export runtime shall consume existing MappingDefinition structures without introducing mandatory schema package changes.

Future enhancements may introduce:

```text
Mapping Id

Mapping Version

Active Mapping

Destination References
```

without affecting Sprint 1 deliverables.

---

# 7. Destination Runtime

## Purpose

Execute payload delivery.

---

## Connector Contract

```csharp
IDestinationConnector
```

---

## V1 Connectors

### Priority 1

```text
REST API
```

---

### Priority 2

```text
Database
```

Supported:

```text
SQL Server

PostgreSQL
```

---

### Priority 3

```text
CSV Export
```

---

## Future Connectors

```text
SAP

Dynamics 365

Salesforce

NetSuite

SharePoint

Oracle ERP
```

---

# 8. Delivery Tracking

## Purpose

Provide operational visibility.

---

## Delivery States

```csharp
Queued

Running

Succeeded

Failed
```

---

## DeliveryRecord

```text
Id

ExportJobId

DestinationId

Attempt

Status

StartedAt

CompletedAt

Duration

ErrorMessage

FailureCode

IsFinalFailure
```

---

## FailureCode Examples

```text
ConnectorFailure

AuthenticationFailure

MappingValidationFailure

PayloadGenerationFailure

DestinationUnavailable

Timeout
```

---

# 8A. Destination Strategy

## V1 Destination Model

A single export mapping may reference exactly one destination.

Relationship:

```text
Schema
 ↓
Export Mapping
 ↓
Destination
```

---

### Allowed

```text
Invoice Processing
 ↓
Invoice API Mapping
 ↓
Accounts Payable API
```

---

### Not Allowed

```text
Invoice Processing
 ↓
Invoice API Mapping
 ↙       ↓        ↘
SAP      SQL      REST
```

---

## Rationale

Single destination per mapping simplifies:

```text
Audit

Retry

Delivery

Tracking

Support
```

---

## Future Scope

Multi-destination routing may be added in future versions.

Example:

```text
Invoice
 ↓
SAP

Invoice
 ↓
Archive

Invoice
 ↓
Data Lake
```

---

# Acceptance Criteria

### AC-DST-001

```gherkin
Given an Export Mapping exists

When DestinationId is assigned

Then exactly one active destination is allowed
```

---

### AC-DST-002

```gherkin
Given an Export Mapping already references a destination

When another destination is configured

Then validation fails
```

---

### AC-DST-003

```gherkin
Given an ExportJob is created

When destination resolution occurs

Then a single destination configuration is returned
```

---

# 8B. Export State Machine

## Lifecycle

```text
Pending
 ↓
Queued
 ↓
Exporting
 ↓────────────┐
 ↓            │
Exported      │
              │
              ▼
            Failed
              │
              ▼
            Queued
```

---

### Permanent Failure Flow

```text
Failed
 ↓
Failed
 ↓
Failed
 ↓
FailedPermanent
```

---

## Valid Transitions

| From | To |
|--------|--------|
| Pending | Queued |
| Queued | Exporting |
| Exporting | Exported |
| Exporting | Failed |
| Failed | Queued |
| Failed | FailedPermanent |

---

## Invalid Transitions

```text
Pending → Exported

Pending → FailedPermanent

Exported → Failed

Exported → Queued

FailedPermanent → Queued
```

---

# Retry Rules

Default:

```text
Maximum Attempts = 3

Attempt 1 is the initial execution.

Attempts 2 and 3 are retries.

After the third failed attempt:

ExportStatus = FailedPermanent

```
---

# Acceptance Criteria

### AC-EXP-001

```gherkin
Given ReviewCompleted occurs

When ExportJob is created

Then ExportStatus = Pending
```

---

### AC-EXP-002

```gherkin
Given ExportStatus = Pending

When scheduler picks up the job

Then ExportStatus becomes Queued
```

---

### AC-EXP-003

```gherkin
Given ExportStatus = Queued

When export begins

Then ExportStatus becomes Exporting
```

---

### AC-EXP-004

```gherkin
Given ExportStatus = Exporting

When delivery succeeds

Then ExportStatus becomes Exported
```

---

### AC-EXP-005

```gherkin
Given ExportStatus = Exporting

When delivery fails

Then ExportStatus becomes Failed
```

---

### AC-EXP-006

```gherkin
Given ExportStatus = Failed

When AttemptNumber < MaximumAttempts

Then ExportJob is requeued
```

---

### AC-EXP-007

```gherkin
Given ExportStatus = Failed

When AttemptNumber reaches MaximumAttempts

Then ExportStatus becomes FailedPermanent
```

---

### AC-EXP-008

```gherkin
Given ExportStatus = FailedPermanent

When automatic retry executes

Then retry is rejected
```

---

# 9. Retry Framework

## Default Policy

```text
Attempt 1 (Initial Execution)

Attempt 2

Attempt 3

FailedPermanent
```
---
The initial execution counts as Attempt 1.

FailedPermanent is reached after the third failed attempt.
---

## Configurable Per Destination

```text
Retry Count

Retry Interval

Timeout
```

---

# 10. Audit & History Integration

## Required Events

```csharp
ExportQueued

ExportStarted

ExportSucceeded

ExportFailed

ExportMarkedPermanentFailure
```

---

## Success Timeline

```text
ReviewCompleted

ExportQueued

ExportStarted

ExportSucceeded
```

---

## Failure Timeline

```text
ReviewCompleted

ExportQueued

ExportStarted

ExportFailed
```

---

## Permanent Failure Timeline

```text
ReviewCompleted

ExportQueued

ExportStarted

ExportFailed

ExportMarkedPermanentFailure
```

---

# 11. Monitoring Framework

## Health States

```csharp
Healthy

Warning

Offline
```

---

## ConnectorHealth Entity

```text
Id

ConnectorType

Status

LastSuccess

LastFailure
```

---

## Required Metrics

```text
Documents Exported

Documents Failed

Success Rate

Average Delivery Duration

Last Success

Last Failure
```

---

# 12. User Stories

## US-001 Auto Create Export Job

```gherkin
Given a document reaches Completed

When ReviewCompleted is published

Then ExportJob is created

And ExportStatus becomes Pending
```

---

## US-002 Resolve Mapping

```gherkin
Given an active mapping exists

When ExportJob is created

Then MappingId is assigned
```

---

## US-003 Resolve Destination

```gherkin
Given mapping references a destination

When destination resolution occurs

Then the active destination configuration is returned
```

---

## US-004 Generate Payload

```gherkin
Given extraction data exists

When payload generation executes

Then destination payload is created
```

---

## US-005 Execute Delivery

```gherkin
Given an ExportJob is queued

When connector execution succeeds

Then ExportStatus becomes Exported
```

---

## US-006 Retry Failed Delivery

```gherkin
Given an ExportJob failed

When retry conditions are met

Then ExportJob is requeued
```

---

## US-007 Audit Export Lifecycle

```gherkin
Given export operations occur

Then ExportQueued exists

And ExportStarted exists

And ExportSucceeded or ExportFailed exists
```

---

# 13. API Contracts

## GET /api/v1/exports

### Response

```json
{
  "items": [
    {
      "id": "exp-001",
      "documentId": "doc-001",
      "documentName": "invoice.pdf",
      "status": "Pending",
      "destinationName": "Accounts Payable API"
    }
  ]
}
```

---

## GET /api/v1/exports/{id}

### Response

```json
{
  "id": "exp-001",
  "status": "Queued",
  "destination": {
    "id": "dest-001",
    "name": "Accounts Payable API"
  },
  "mapping": {
    "id": "map-001",
    "name": "Invoice API Mapping"
  }
}
```

---

## POST /api/v1/exports/{id}/retry

### Response

```json
{
  "status": "Queued",
  "attempt": 2
}
```

---

## GET /api/v1/documents/{id}/export-status

### Response

```json
{
  "documentId": "doc-001",
  "documentStatus": "Completed",
  "exportStatus": "Exported"
}
```

---

## GET /api/v1/exports/{id}/history

### Response

```json
{
  "exportId": "exp-001",
  "events": [
    {
      "event": "ExportQueued",
      "timestamp": "2026-11-16T10:20:00Z"
    },
    {
      "event": "ExportStarted",
      "timestamp": "2026-11-16T10:21:00Z"
    },
    {
      "event": "ExportSucceeded",
      "timestamp": "2026-11-16T10:21:05Z"
    }
  ]
}
```

---

# 14. Sequence Diagrams

## Review Completion Flow

```text
Reviewer
   ↓
Approve
   ↓
Review Service
   ↓
Completed
   ↓
ReviewCompleted Event
   ↓
CreateExportJobHandler
   ↓
Resolve Mapping
   ↓
Resolve Destination
   ↓
Create ExportJob
   ↓
Pending
```

---

## Export Execution Flow

```text
Export Scheduler
      ↓
Pending Job
      ↓
Mapping Resolver
      ↓
Payload Builder
      ↓
Connector
      ↓
Success → Exported

Failure → Failed
```

---

## Retry Flow

```text
Failed
  ↓
Retry Engine
  ↓
Retries Left?
  ↓
Yes → Queued

No → FailedPermanent
```

---

# 15. Error Handling

## ERR-001 Mapping Not Found

```json
{
  "code":"MappingNotFound",
  "message":"No active export mapping found."
}
```

---

## ERR-002 Mapping Validation Failure

```json
{
  "code":"MappingValidationFailed",
  "message":"Required destination field is missing."
}
```

---

## ERR-003 Destination Not Found

```json
{
  "code":"DestinationNotFound",
  "message":"Destination configuration not found."
}
```

---

## ERR-004 Connector Failure

```json
{
  "code":"ConnectorFailure",
  "message":"Destination unavailable."
}
```

---

## ERR-005 Payload Generation Failure

```json
{
  "code":"PayloadGenerationFailed",
  "message":"Unable to generate payload."
}
```

---

## ERR-006 FailedPermanent

```json
{
  "code":"FailedPermanent",
  "message":"Maximum retry attempts exceeded. Manual intervention required."
}
```

---

# 16. Persistence Requirements

## Sprint 1 Persistence Strategy

Bold IDP currently uses repository abstractions with in-memory implementations.

Sprint 1 shall follow the existing repository architecture and introduce:

```text
Repository Interfaces

InMemory Repository Implementations
```

Sprint 1 shall NOT introduce:

```text
Entity Framework Core

DbContext

Database Providers

SQL Dependencies

Database Migrations
```

Future persistence providers may be added without requiring modifications to Domain or Application layers.

### Future Persistence Roadmap

Potential future providers:

```text
PostgreSQL

SQL Server

Cosmos DB
```

Repository abstractions introduced in Sprint 1 must allow future providers without changes to Domain or Application layers.

---

## ExportJob

```text
Id
DocumentId
SchemaId
ExportMappingId
ExportMappingVersion
DestinationId
Status
Attempts
PayloadSnapshot
PayloadHash
CorrelationId
CreatedOn
UpdatedOn
```

---

## DeliveryRecord

```text
Id
ExportJobId
DestinationId
Attempt
Status
FailureCode
ErrorMessage
Duration
StartedAt
CompletedAt
```

---

## ConnectorHealth

```text
Id
ConnectorType
Status
LastSuccess
LastFailure
```
## DeliveryAttempt

```text
Id
ExportJobId
AttemptNumber
CorrelationId
StartedAt
CompletedAt
Duration
RequestPayload
ResponsePayload
ResponseCode
Result
FailureReason
```
---

# 16A. Sprint 1 Architectural Constraints

## Existing Repository Architecture

Bold IDP currently follows:

```text
Repository Interfaces

InMemory Repository Implementations

Hosted Services

MediatR Application Layer
```

Sprint 1 shall align with this architecture.

---

### Tenant Scope

Export Runtime is implemented as a single-tenant feature in Sprint 1.

Tenant-aware export isolation is future scope and is not required for Sprint 1.

---

## Explicitly Out Of Scope

```text
Entity Framework Core

Database Migrations

Outbox Pattern

Distributed Locks

Cross-process Scheduler Recovery
```

---

## Explicitly In Scope

```text
Export Runtime Foundation

ExportJob Lifecycle

ReviewCompleted Integration

REST Connector

Retry Framework

Audit Framework

Export APIs

Monitoring
```

---

# 17. Sprint Scope

## Must Complete

✅ ExportJob Aggregate

✅ Export Status Lifecycle

✅ ReviewCompleted Event

✅ Export Mapping Resolver

✅ Payload Builder

✅ Destination Resolver

✅ Delivery Tracking

✅ Export APIs

✅ Export Audit Events

✅ Retry Framework

---

# 18. Definition Of Done

✅ ExportJob automatically created after document completion

✅ Mapping resolution works

✅ Destination resolution works

✅ Payload generation works

✅ Delivery execution works

✅ Retry handling works

✅ FailedPermanent workflow implemented

✅ Audit trail implemented

✅ Export APIs implemented

✅ Integration tests pass

✅ No breaking changes introduced

✅ Review workflow remains unchanged

---

# 19. Expected End State

```text
Upload
 ↓
Processing
 ↓
Review
 ↓
Completed
 ↓
ReviewCompleted Event
 ↓
ExportJob
 ↓
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Exported
```

or

```text
Upload
 ↓
Processing
 ↓
Review
 ↓
Completed
 ↓
ExportJob
 ↓
Pending
 ↓
Queued
 ↓
Exporting
 ↓
Failed
 ↓
FailedPermanent
```

The resulting architecture aligns with enterprise integration patterns used by Rossum, ABBYY Vantage, UiPath Document Understanding, Hyperscience, and Azure AI Document Intelligence.

# 20. Data Ownership Model

## Purpose

Establish clear ownership boundaries between document processing, export processing, delivery execution, and monitoring.

This prevents duplicated state, conflicting updates, and coupling between review and integration workflows.

---

## Document Ownership

Document entity owns:

```text
Document Lifecycle

Schema Association

Classification

Extraction

Validation

Review State

Approval State

Rejection State
```

Supported document statuses:

```csharp
Processing

ReviewRequired

InReview

Completed

Rejected

Failed
```

---

## ExportJob Ownership

ExportJob owns:

```text
Export Lifecycle

Export State

Mapping Resolution

Destination Resolution

Payload Snapshot

Export Audit History
```

Supported export statuses:

```csharp
Pending

Queued

Exporting

Exported

Failed

FailedPermanent
```

---

## DeliveryRecord Ownership

DeliveryRecord owns:

```text
Delivery Attempts

Execution Metrics

Connector Responses

Connector Failures

Attempt History
```

---

## ConnectorHealth Ownership

ConnectorHealth owns:

```text
Availability Monitoring

Success Metrics

Failure Metrics

Connectivity Status
```

---

## Critical Rule

Document lifecycle and export lifecycle are independent.

The following state combination is valid:

```text
Document Status = Completed

Export Status = FailedPermanent
```

This means:

```text
Review completed successfully.

Export failed permanently.
```

---

## Acceptance Criteria

### AC-OWN-001

```gherkin
Given a document is Completed

When export fails permanently

Then document status remains Completed
```

---

### AC-OWN-002

```gherkin
Given an ExportJob fails

Then document lifecycle remains unchanged
```

---

### AC-OWN-003

```gherkin
Given export succeeds

Then document status is not modified
```

---

# 21. Idempotency Rules

## Purpose

Prevent duplicate exports.

Enterprise destination systems frequently reject duplicate transactions or create inconsistent business records.

Examples:

```text
Duplicate SAP Invoice

Duplicate Payment Request

Duplicate Purchase Order

Duplicate CRM Record
```

---

## Export Execution Idempotency

Every ExportJob must have:

```text
Unique ExportJobId
```

---

## Idempotency Key

Connector requests must include:

```text
ExportJobId
```

or derived unique id.

Examples:

```text
ExportJobId

DocumentId + ExportJobId

DocumentId + MappingVersion + ExportJobId
```

---

## Exported Job Protection

A successfully exported job cannot be exported again automatically.

---

## Acceptance Criteria

### AC-IDEM-001

```gherkin
Given ExportJob status is Exported

When scheduler attempts execution again

Then execution is skipped
```

---

### AC-IDEM-002

```gherkin
Given ExportJob is Exported

When Retry API is invoked

Then retry is rejected
```

---

### AC-IDEM-003

```gherkin
Given duplicate execution occurs

When ExportJobId matches existing execution

Then destination connector does not create duplicate delivery
```

---

# 22. Document Status vs Export Status

## Purpose

Eliminate ambiguity between document processing and export processing.

---

## Document Status Lifecycle

```text
Processing

ReviewRequired

InReview

Completed

Rejected

Failed
```

---

## Export Status Lifecycle

```text
Pending

Queued

Exporting

Exported

Failed

FailedPermanent
```

---

## Rules

### Rule 1

Document status cannot be modified by export execution.

---

### Rule 2

Export status cannot modify review lifecycle.

---

### Rule 3

Rejected documents cannot generate ExportJobs.

---

### Rule 4

Completed documents may create ExportJobs.

---

## Example Valid State Combinations

```text
Completed
+
Pending
```

---

```text
Completed
+
Exported
```

---

```text
Completed
+
FailedPermanent
```

---

## Example Invalid State Combinations

```text
Rejected
+
Exported
```

---

```text
Rejected
+
Queued
```

---

## Acceptance Criteria

### AC-STAT-001

```gherkin
Given document status is Rejected

When export processing executes

Then ExportJob is not created
```

---

### AC-STAT-002

```gherkin
Given document status is Completed

When export lifecycle progresses

Then document status remains Completed
```

---

# 23. Mapping Snapshot Versioning

## Purpose

Ensure export reproducibility and audit compliance.

Mappings may evolve after documents are processed.

Historical exports must remain traceable.

---
### Sprint 1 Mapping Strategy

Existing MappingDefinition contracts shall remain unchanged.

Export Runtime shall create immutable snapshots during ExportJob creation using the active mapping definition available at that time.

Sprint 1 shall not introduce breaking changes to existing schema package serialization contracts.
---

## Snapshot Rule

When ExportJob is created:

Capture:

```text
ExportMappingId

ExportMappingVersion

DestinationId

Generated Payload Snapshot
```

---

## Immutable Snapshot

Existing ExportJobs must never use newer mapping versions.

---

## Example

Current mapping:

```text
Invoice Mapping V3
```

ExportJob created:

```text
Mapping Version = 3
```

---

Mapping updated:

```text
Invoice Mapping V7
```

Existing ExportJob remains:

```text
Version 3
```

---

## Acceptance Criteria

### AC-MAP-001

```gherkin
Given ExportJob was created using Mapping Version 3

When Mapping Version 4 is published

Then ExportJob remains associated with Version 3
```

---

### AC-MAP-002

```gherkin
Given ExportJob executes

Then payload is generated using the stored mapping version
```

---

# 24. ExportJob Creation Rules

## Purpose

Define behavior when export preparation fails.

---

## Rule 1

Completed documents must always attempt export preparation.

---

## Rule 2

ExportJob visibility is preferred over silent failure.

---

## Required Behaviour

Even when export preparation fails:

```text
Mapping Missing

Destination Missing

Configuration Invalid
```

an ExportJob record must still exist.

---

## Failure Example

Document:

```text
Completed
```

---

No active mapping exists.

---

Create:

```text
ExportJob
```

with:

```text
Status = FailedPermanent

FailureCode = MappingNotFound
```

---

## Benefits

Operations teams can:

```text
Find failed exports

Correct configuration

Retry manually
```

---

## Event Requirements

Failures during ExportJob creation must record:

```text
ExportJobCreated

ExportFailed

ExportMarkedPermanentFailure
```

---

## Acceptance Criteria

### AC-JOB-001

```gherkin
Given document becomes Completed

When active export mapping exists

Then ExportJob is created
```

---

### AC-JOB-002

```gherkin
Given document becomes Completed

When no export mapping exists

Then ExportJob is still created

And Status = FailedPermanent
```

---

### AC-JOB-003

```gherkin
Given destination configuration is invalid

When ExportJob is created

Then ExportJob Status = FailedPermanent
```

---

### AC-JOB-004

```gherkin
Given ExportJob creation fails validation

Then audit events are recorded
```

---

# 25. Delivery Attempt History

## Purpose

Provide enterprise-grade delivery diagnostics.

Support teams must understand exactly what happened for each retry.

---

## DeliveryAttempt Entity

```text
Id
ExportJobId
AttemptNumber
CorrelationId
StartedAt
CompletedAt
Duration
RequestPayload
ResponsePayload
ResponseCode
Result
FailureReason
```

---

## Relationships

```text
ExportJob
   ↓
DeliveryRecord
   ↓
DeliveryAttempt
```

---

## Example

```text
ExportJob
   ↓
Attempt 1 → Timeout

Attempt 2 → HTTP 500

Attempt 3 → Success
```

---

## API Requirement

### GET /api/v1/exports/{id}/attempts

Response:

```json
{
    "exportId": "exp-001",
    "attempts": [
        {
            "attemptNumber": 1,
            "result": "Failed",
            "responseCode": "Timeout"
        },
        {
            "attemptNumber": 2,
            "result": "Failed",
            "responseCode": "500"
        },
        {
            "attemptNumber": 3,
            "result": "Succeeded",
            "responseCode": "200"
        }
    ]
}
```

---

## Acceptance Criteria

### AC-ATT-001

```gherkin
Given delivery execution occurs

Then a DeliveryAttempt is recorded
```

---

### AC-ATT-002

```gherkin
Given export retry occurs

Then a new DeliveryAttempt record is created
```

---

### AC-ATT-003

```gherkin
Given support views delivery history

Then all attempts are returned in chronological order
```

---

# 26. Non-Functional Requirements

## NFR-001 Export Job Creation

Requirement:

```text
ExportJob must be created within 2 seconds of document completion.
```

---

## NFR-002 Delivery Throughput

Requirement:

```text
Minimum 1,000 exports per hour.
```

---

## NFR-003 Retry Reliability

Requirement:

```text
No retry attempt may be skipped once queued.
```

---

## NFR-004 Audit Retention

Requirement:

```text
Export audit history retained for minimum 365 days once durable persistence is introduced.

Sprint 1 in-memory implementation does not guarantee restart-safe retention.
```

---

## NFR-005 Payload Traceability

Requirement:

```text
Every successful export must be traceable to:

Document
Mapping Version
Destination
Payload Snapshot
```

---

## NFR-006 Availability

Requirement:

```text
Export scheduler availability ≥ 99.5%
```

---

## NFR-007 Monitoring

Requirement:

```text
Export failures must appear in monitoring APIs within 60 seconds.
```

---

# 27. Final Implementation Readiness Checklist

Implementation may begin only when:

✅ Data ownership model implemented

✅ Idempotency rules implemented

✅ Status ownership enforced

✅ Mapping snapshot versioning implemented

✅ ExportJob creation rules implemented

✅ DeliveryAttempt tracking implemented

✅ Retry framework implemented

✅ Audit events implemented

✅ Export APIs implemented

✅ Monitoring hooks implemented

✅ Non-functional requirements addressed

✅ Integration tests pass

✅ No breaking changes introduced

✅ Review workflow remains unchanged

# 28. Correlation & Traceability Strategy

## Purpose

Provide end-to-end traceability across:

```text
Review Workflow

Export Runtime

Delivery Execution

Audit History

Monitoring

Support Operations
```

---

## CorrelationId

Every export operation must generate and preserve a:

```text
CorrelationId
```

that remains constant throughout the export lifecycle.

---

## Generation Rules

When:

```text
ReviewCompleted
```

is raised

Generate:

```text
CorrelationId
```

if one does not already exist.

---

## Propagation Rules

The same CorrelationId shall be attached to:

```text
ReviewCompleted

ExportJob

DeliveryRecord

DeliveryAttempt

Audit Events

Monitoring Events

Destination Requests
```

---

## ExportJob Extension

Add:

```text
CorrelationId
```

to ExportJob.

---

## DeliveryRecord Extension

Add:

```text
CorrelationId
```

to DeliveryRecord.

---

## DeliveryAttempt Extension

Add:

```text
CorrelationId
```

to DeliveryAttempt.

---

## Example

```text
CorrelationId

corr-9c7a26d7
```

appears in:

```text
ReviewCompleted

ExportQueued

ExportStarted

DeliveryAttempt #1

DeliveryAttempt #2

ExportSucceeded
```

---

## Acceptance Criteria

### AC-CORR-001

```gherkin
Given ReviewCompleted is published

When ExportJob is created

Then CorrelationId is assigned
```

---

### AC-CORR-002

```gherkin
Given ExportJob exists

When DeliveryAttempt is created

Then CorrelationId matches ExportJob
```

---

### AC-CORR-003

```gherkin
Given support investigates an export

Then all related records can be retrieved using CorrelationId
```

---

# 29. Payload Snapshot Strategy

## Purpose

Ensure complete auditability and reproducibility.

---

## Snapshot Definition

PayloadSnapshot represents:

```text
The exact outbound payload generated after:

Mapping Resolution

Transformation Execution

Default Value Application

Field Mapping Completion
```

---

## PayloadSnapshot Is NOT

```text
Raw OCR Result

Raw Extraction Result

Source Document Metadata
```

---

## Storage Requirement

ExportJob must persist:

```text
PayloadSnapshot

PayloadHash
```

at creation time.

---

## Immutable Rule

Payload snapshots must never be updated after ExportJob creation.

---

## Audit Example

```text
Document:
INV-1001

Export Mapping:
Invoice API V5

Payload Snapshot:
{
  "invoiceNo":"INV-1001",
  "amount":1000
}

Payload Hash:
3a7eb...
```

---

## Acceptance Criteria

### AC-PAY-001

```gherkin
Given ExportJob is created

When payload generation completes

Then PayloadSnapshot is stored
```

---

### AC-PAY-002

```gherkin
Given Mapping Version changes

When ExportJob executes

Then original PayloadSnapshot remains unchanged
```

---

### AC-PAY-003

```gherkin
Given export audit is requested

Then PayloadSnapshot can be retrieved
```

---

# 30. Manual Retry Policy

## Purpose

Enable controlled recovery after permanent failures.

---

## Automatic Retry Rules

Automatic retries stop when:

```text
ExportStatus = FailedPermanent
```

---

## Manual Retry Rules

Operations users may request:

```text
Manual Retry
```

after:

```text
Destination Fix

Credential Update

Mapping Repair

Configuration Change
```

---

## Manual Retry Behavior

Manual retry does NOT:

```text
Reset ExportJob
```

---

Instead:

```text
Create New DeliveryAttempt

Increment Attempt Number

Append Audit Event
```

---

## Export Status Change

From:

```text
FailedPermanent
```

To:

```text
Queued
```

only via explicit manual retry.

---

## Audit Events

Add:

```csharp
ExportManualRetryRequested

ExportManualRetryStarted
```

---

## Acceptance Criteria

### AC-MAN-001

```gherkin
Given ExportStatus = FailedPermanent

When Manual Retry API is invoked

Then ExportStatus becomes Queued
```

---

### AC-MAN-002

```gherkin
Given Manual Retry occurs

Then a new DeliveryAttempt is created
```

---

### AC-MAN-003

```gherkin
Given Manual Retry occurs

Then ExportManualRetryRequested event is recorded
```

---

# 31. Scheduler Processing Model

## Purpose

Define deterministic runtime behavior.

---

### Sprint 1 Scheduler Storage Note

Export Runtime uses repository abstractions with in-memory implementations.

Scheduler recovery guarantees apply only during application uptime.

Cross-process recovery and restart-safe execution require future durable persistence providers.

---

## V1 Scheduler Architecture

Export processing will use:

```text
Background Processing Service
```

inside Bold IDP.

---

## Polling Strategy

Poll:

```text
Pending ExportJobs
```

every:

```text
30 seconds
```

Default configuration.

---

## Processing Flow

```text
Find Pending Jobs

Acquire Lock

Move To Queued

Execute Export

Update Status

Record DeliveryAttempt
```

---

## Concurrency Rules

A job may only be processed once at a time.

---

## Locking Requirement

Before execution:

```text
Acquire ExportJob Execution Lock
```

---

## Scheduler Failure

If scheduler crashes:

```text
Queued

Exporting
```

jobs must be recoverable.

---

## Recovery Rule

Jobs stuck in:

```text
Exporting
```

longer than:

```text
15 minutes
```

must be reset to:

```text
Queued
```

for reprocessing.

---

## Acceptance Criteria

### AC-SCH-001

```gherkin
Given Pending ExportJobs exist

When scheduler executes

Then jobs are picked up within 30 seconds
```

---

### AC-SCH-002

```gherkin
Given ExportJob is executing

When another scheduler instance finds it

Then duplicate execution is prevented
```

---

### AC-SCH-003

```gherkin
Given scheduler crashes

When recovery process runs

Then stuck jobs are re-queued
```

---
# 32. Server Implementation Work Breakdown

## EPIC-1 Export Runtime Foundation

### TASK-001 Export Status Model

Implement:

```text
ExportStatus Enum

Pending
Queued
Exporting
Exported
Failed
FailedPermanent
```

Deliverables:

```text
Sprint 1 follows the existing in-memory repository architecture.

No Entity Framework Core migrations shall be created.

Domain Models

Repository Abstractions

InMemory Repository Implementations

Tests

```

---

### TASK-002 ExportJob Aggregate

Implement:

```text
ExportJob

PayloadSnapshot

PayloadHash

CorrelationId

Version Tracking
```

---

### TASK-003 ReviewCompleted Event

Implement:

```text
Reuse Existing ReviewCompleted Event
```

Requirements:

```text
Use existing ReviewCompleted event.

Do not create a new ReviewCompletedDomainEvent type.

Extend the existing review event pipeline.
```

---

### TASK-004 CreateExportJobHandler

Implement:

```text
Mapping Resolution

Destination Resolution

ExportJob Creation

Failure Handling
```

---

## EPIC-2 Export Mapping Runtime

### TASK-005 Export Mapping Resolver

Implement:

```text
IExportMappingResolver

Active Mapping Resolution

Mapping Validation
```

---

### TASK-006 Payload Builder

Implement:

```text
Field Mapping

Transformation Application

Payload Snapshot Generation
```

---

## EPIC-3 Destination Runtime

### TASK-007 Connector Framework

Implement:

```csharp
IDestinationConnector
```

---

### TASK-008 REST API Connector

Implement:

```text
Authentication

Headers

Body Delivery

Response Handling
```

---

## EPIC-4 Delivery Execution

### TASK-009 DeliveryRecord

Implement:

```text
DeliveryRecord

Failure Codes

Metrics
```

---

### TASK-010 DeliveryAttempt

Implement:

```text
Attempts

Response Storage

Timing Data
```

---

## EPIC-5 Retry & Recovery

### TASK-011 Retry Engine

Implement:

```text
Retry Count

Retry Scheduling

FailedPermanent
```

---

### TASK-012 Manual Retry API

Implement:

```http
POST /api/v1/exports/{id}/retry
```

---

### TASK-013 Scheduler Recovery

Implement:

```text
Exporting Timeout Recovery

Queue Restoration
```

---

## EPIC-6 Auditing

### TASK-014 Export Events

Implement:

```text
ExportQueued

ExportStarted

ExportSucceeded

ExportFailed

ExportMarkedPermanentFailure

ExportManualRetryRequested

ExportManualRetryStarted
```

---

## EPIC-7 APIs

### TASK-015 Export APIs

Implement:

```http
GET /exports

GET /exports/{id}

GET /exports/{id}/history

GET /exports/{id}/attempts

GET /documents/{id}/export-status
```

---

## EPIC-8 Monitoring

### TASK-016 ConnectorHealth

Implement:

```text
Health States

Success Tracking

Failure Tracking
```

---

### TASK-017 Monitoring Hooks

Implement:

```text
Metrics Collection

Failure Reporting

Audit Reporting
```

---

# Final Status

After adding Sections:

```text
28. Correlation & Traceability Strategy
29. Payload Snapshot Strategy
30. Manual Retry Policy
31. Scheduler Processing Model
32. Server Implementation Work Breakdown
```

the specification is effectively **implementation-contract quality** and can be handed to Claude, GPT, Copilot, Cursor, or a human engineering team as the primary server-side implementation specification.