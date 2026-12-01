# S-003A Step 3 - In-Memory Repository Implementations
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Implement production-ready in-memory repository implementations for the repository contracts defined in Step 2.

These implementations will allow the complete asynchronous document processing workflow to function without requiring a database while maintaining a seamless migration path to:

```text
EF Core
SQL Server
PostgreSQL
Hangfire
Cosmos DB
MongoDB
Azure Storage
Batch Upload
```

No application services should require modification when transitioning from in-memory repositories to database-backed repositories.

---

# Purpose

Create the initial repository implementations for:

```text
Document Persistence

Processing Job Persistence
```

These repositories become the active persistence mechanism for:

```text
Upload Workflow

Background Processing

Status Tracking

Repository Screen

Review Workspace

Future Batch Upload
```

until persistent storage is introduced.

---

# Architecture

## Dependency Flow

```text
Domain Layer
↑
Application Layer
↑
Repository Contracts
↑
InMemory Repository Implementations
```

Application services depend only on:

```text
IDocumentRepository

IProcessingJobRepository
```

Infrastructure provides the current implementation.

---

# Repository 1 - InMemoryDocumentRepository

## Purpose

Provide thread-safe storage and retrieval for Document entities without using a database.

---

## Responsibilities

Support:

```text
Document Creation

Document Retrieval

Document Updates

Document Listing

Document Existence Checks
```

---

## Storage Mechanism

Use:

```csharp
ConcurrentDictionary<Guid, Document>
```

Reason:

```text
Thread Safe

Multi-Request Safe

Background Worker Safe
```

---

## Location

```text
Infrastructure
│
├── Repositories
│
│   └── InMemory
│
│       └── InMemoryDocumentRepository.cs
```

---

## Interface

Implements:

```csharp
IDocumentRepository
```

---

## Supported Operations

### SaveAsync

Purpose:

Store a newly created document.

Workflow:

```text
Upload
↓
Create Document
↓
SaveAsync
```

---

### GetAsync

Purpose:

Retrieve document by identifier.

Used by:

```text
Review Workspace

Status API

Background Processor
```

---

### GetAllAsync

Purpose:

Retrieve all documents.

Used by:

```text
Repository Screen
```

---

### UpdateAsync

Purpose:

Update document.

Examples:

```text
Status

CurrentStage

Progress
```

Used by:

```text
Background Worker
```

---

### ExistsAsync

Purpose:

Verify document existence.

Used by:

```text
Review Validation

Status Tracking

Upload Validation
```

---

# Repository 2 - InMemoryProcessingJobRepository

## Purpose

Provide thread-safe storage and tracking of asynchronous processing jobs.

---

## Responsibilities

Support:

```text
Job Creation

Job Tracking

Job Progress Updates

Queued Job Retrieval

Job Monitoring
```

---

## Storage Mechanism

Use:

```csharp
ConcurrentDictionary<Guid, DocumentProcessingJob>
```

Reason:

```text
Thread Safe

Worker Safe

Multi Request Safe
```

---

## Location

```text
Infrastructure
│
├── Repositories
│
│   └── InMemory
│
│       └── InMemoryProcessingJobRepository.cs
```

---

## Interface

Implements:

```csharp
IProcessingJobRepository
```

---

## Supported Operations

### SaveAsync

Purpose:

Store newly created processing jobs.

Workflow:

```text
Upload
↓
Create Job
↓
SaveAsync
```

---

### GetAsync

Purpose:

Retrieve processing job.

Used by:

```text
Status Tracking

Job Monitoring

Background Processor
```

---

### UpdateAsync

Purpose:

Update:

```text
Status

CurrentStage

Progress
```

Used by:

```text
Background Worker
```

---

### GetQueuedJobsAsync

Purpose:

Return jobs awaiting processing.

Criteria:

```text
Status == Queued
```

Used by:

```text
BackgroundDocumentProcessor
```

---

### GetAllAsync

Purpose:

Retrieve all jobs.

Used by:

```text
Monitoring

Administration

Future Dashboard
```

---

# Repository Design Rules

Repositories must:

✅ Implement repository contracts exactly

✅ Be thread-safe

✅ Be asynchronous

✅ Return domain models

✅ Hide storage implementation details

✅ Support future replacement

---

# Thread Safety Requirements

Use:

```csharp
ConcurrentDictionary
```

Only.

No:

```text
Dictionary

Collection<T>

List<T> without synchronization
```

---

# Missing Entity Behavior

Repositories must never throw exceptions for missing entities.

Instead:

```csharp
GetAsync()
```

returns:

```csharp
null
```

---

# Performance Requirements

Support:

```text
100 Documents

500 Documents

1000+ Documents
```

in memory.

Repository operations should be:

```text
O(1)
```

where possible.

---

# Dependency Rules

Repositories may reference:

```text
Domain Project

Repository Contracts
```

Repositories must not reference:

```text
Controllers

Storage Providers

Queue Services

Background Services

UI Components
```

---

# Folder Structure

Create:

```text
Infrastructure
│
├── Repositories
│
│   └── InMemory
│
│       ├── InMemoryDocumentRepository.cs
│       └── InMemoryProcessingJobRepository.cs
```

---

# Namespace Standards

## Document Repository

```csharp
Bold.IDP.Infrastructure.Repositories.InMemory
```

---

## Processing Job Repository

```csharp
Bold.IDP.Infrastructure.Repositories.InMemory
```

---

# Future Compatibility Requirements

The following future implementations must be possible without changing application services.

---

## Document Repository

```text
InMemoryDocumentRepository

EfDocumentRepository

SqlDocumentRepository

PostgreSqlDocumentRepository

CosmosDocumentRepository
```

---

## Job Repository

```text
InMemoryProcessingJobRepository

EfProcessingJobRepository

HangfireProcessingJobRepository
```

---

# Unit Testing Requirements

Create:

```text
InMemoryDocumentRepositoryTests

InMemoryProcessingJobRepositoryTests
```

---

## Document Repository Tests

Validate:

```text
Save Document

Get Document

Update Document

Document Exists

Retrieve All Documents
```

---

## Processing Job Tests

Validate:

```text
Save Job

Get Job

Update Job

Retrieve Queued Jobs

Retrieve All Jobs
```

---

# Verification Scenarios

## Scenario 1 - Document Persistence

```text
Create Document
↓
Save Document
↓
Retrieve Document
```

Expected:

✅ Same document returned

---

## Scenario 2 - Document Updates

```text
Save Document

Status = Queued

↓

Update

Status = Processing
```

Expected:

✅ Updated data persisted

---

## Scenario 3 - Processing Job Queue

```text
Create Job

Status = Queued

↓

Retrieve Queued Jobs
```

Expected:

✅ Job returned

---

## Scenario 4 - Processing Completion

```text
Job Queued

↓

Job Processing

↓

Job Completed
```

Expected:

✅ Updates persisted

✅ Queued query excludes completed jobs

---

# Acceptance Criteria

✅ InMemoryDocumentRepository created

✅ InMemoryProcessingJobRepository created

✅ Uses ConcurrentDictionary

✅ Thread-safe implementation

✅ Implements contracts from Step 2

✅ Supports Upload Workflow

✅ Supports Background Processing

✅ Supports Repository Screen

✅ Supports Review Workspace

✅ Returns null for missing entities

✅ Supports asynchronous operations

✅ Unit tests implemented

✅ Future EF Core migration supported

✅ Future SQL Server migration supported

✅ Future Hangfire migration supported

✅ Infrastructure abstraction maintained

---

# Definition Of Done

The application can:

```text
Create Document
↓
Persist Document
↓
Retrieve Document
↓
Update Document
↓
Create Job
↓
Persist Job
↓
Retrieve Job
↓
Retrieve Queued Jobs
↓
Update Job Status
```

without requiring a database.

This establishes the active persistence layer required for:

```text
Step 4 - Background Queue Contract
```

and allows the asynchronous processing workflow to begin operating in a fully local environment.

---

# Expected Outcome

At completion of Step 3:

✅ Repository contracts have working implementations

✅ Upload workflow can store documents

✅ Processing jobs can be tracked

✅ Review Workspace can retrieve documents

✅ Repository screen can list documents

✅ Background worker integration is enabled

✅ No database required

✅ Future database migration requires repository replacement only

✅ Ready for Step 4 – Background Queue Contract