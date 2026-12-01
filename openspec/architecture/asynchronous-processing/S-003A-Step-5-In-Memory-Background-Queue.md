# S-003A Step 5 - In-Memory Background Queue Implementation
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Implement a production-ready in-memory queue implementation for the background queue contract defined in Step 4.

This implementation will enable asynchronous document processing without requiring external queue infrastructure.

The implementation must support:

```text
Upload
↓
Create Processing Job
↓
Queue Job
↓
Background Worker
↓
Process Job
```

while maintaining a seamless migration path to:

```text
Hangfire

Azure Service Bus

RabbitMQ

Amazon SQS

Kafka
```

without requiring application service changes.

---

# Purpose

Create the first working queue implementation for:

```text
IBackgroundJobQueue
```

This implementation becomes the active queue provider that supports:

```text
Upload Workflow

Background Processing

Asynchronous Execution

Batch Upload

Future Distributed Processing
```

until enterprise queue infrastructure is introduced.

---

# Architecture

## Dependency Flow

```text
Application Layer
│
├── IBackgroundJobQueue
│
▼
Infrastructure Layer
│
└── InMemoryBackgroundJobQueue
```

Application services depend only on:

```text
IBackgroundJobQueue
```

Infrastructure provides the implementation.

---

# Queue Implementation

# InMemoryBackgroundJobQueue

## Purpose

Provide a thread-safe asynchronous queue for processing job identifiers.

The queue is responsible only for work coordination.

It is not responsible for:

```text
Document Storage

OCR

Classification

Extraction

Review Processing

Persistence
```

---

# Responsibilities

Support:

```text
Queue New Jobs

Wait For Available Jobs

Return Jobs To Workers

Support Concurrent Processing

Support Cancellation
```

---

# Storage Strategy

Preferred implementation:

```csharp
Channel<Guid>
```

Reason:

✅ Asynchronous

✅ Built-in backpressure support

✅ Thread-safe

✅ Producer/Consumer friendly

✅ Background worker friendly

---

# Alternative

Allowed only if required:

```csharp
ConcurrentQueue<Guid>
```

with additional synchronization logic.

Preferred:

```text
Channel<Guid>
```

---

# Location

```text
Infrastructure
│
├── Queues
│
│   └── InMemory
│
│       └── InMemoryBackgroundJobQueue.cs
```

---

# Interface

Implements:

```csharp
IBackgroundJobQueue
```

---

# Queue Item

The queue stores:

```text
DocumentProcessingJob.JobId
```

Example:

```text
6a09d3af-34db-4f92-b1d4-4d415b0ec5cc
```

---

# QueueAsync

## Purpose

Add a job to the processing queue.

Used by:

```text
Upload Workflow
```

Flow:

```text
Document Uploaded
↓
Create Processing Job
↓
Save Processing Job
↓
QueueAsync(jobId)
```

---

# DequeueAsync

## Purpose

Retrieve the next available processing job.

Used by:

```text
BackgroundDocumentProcessor
```

Flow:

```text
Background Worker
↓
DequeueAsync()
↓
Receive JobId
↓
Process Job
```

---

# Processing Order

Queue must process jobs in:

```text
First In First Out (FIFO)
```

order.

Example:

```text
Job1
↓
Job2
↓
Job3
↓
Job4
```

---

# Thread Safety Requirements

The queue must support:

✅ Multiple producers

✅ Multiple consumers

✅ Concurrent uploads

✅ Concurrent background workers

✅ Application startup queue creation

---

# Cancellation Support

The queue must support:

```csharp
CancellationToken
```

for:

```text
Application Shutdown

Worker Shutdown

Hosted Services
```

---

# Exception Handling

The queue implementation must:

✅ Handle cancellation cleanly

✅ Avoid unhandled exceptions

✅ Avoid deadlocks

✅ Avoid busy waiting

---

# Queue Rules

Queue only:

```text
JobId
```

Do not queue:

```text
Documents

Extraction Results

PDF Files

Classification Results

Page Data
```

Only queue lightweight identifiers.

---

# Dependency Rules

Allowed:

```text
System.Threading.Channels

Domain Layer

Application Contracts
```

---

Forbidden:

```text
EF Core

SQL Server

Hangfire

Azure Service Bus

RabbitMQ

Kafka

Blob Storage
```

---

# Folder Structure

Create:

```text
Infrastructure
│
├── Queues
│
│   └── InMemory
│
│       └── InMemoryBackgroundJobQueue.cs
```

---

# Namespace Standards

```csharp
Bold.IDP.Infrastructure.Queues.InMemory
```

---

# Future Compatibility

This implementation must be replaceable by:

```text
HangfireBackgroundJobQueue

AzureServiceBusQueue

RabbitMqBackgroundQueue

AmazonSqsQueue

KafkaQueue
```

without changing:

```text
UploadService

DocumentProcessingService

BackgroundDocumentProcessor
```

---

# Usage Example

## Upload Service

```csharp
await _queue.QueueAsync(
    job.JobId,
    cancellationToken);
```

---

## Background Worker

```csharp
var jobId =
    await _queue.DequeueAsync(
        cancellationToken);
```

---

# Product-Ready Design Considerations

The queue must support:

```text
Single Document Upload

Multiple Concurrent Uploads

Future Batch Upload

Large Processing Volumes

Background Workers

Hosted Services
```

without redesign.

---

# Unit Testing Requirements

Create:

```text
InMemoryBackgroundJobQueueTests
```

---

# Test Scenarios

## Queue Job

```text
Queue Job A
```

Expected:

✅ Job added

---

## Dequeue Job

```text
Queue Job A

↓

Dequeue
```

Expected:

✅ Job A returned

---

## FIFO Validation

```text
Queue A

Queue B

Queue C
```

Expected:

```text
A

B

C
```

retrieval order.

---

## Multiple Producers

```text
Producer A

Producer B

Producer C
```

Expected:

✅ No exceptions

✅ No lost jobs

---

## Cancellation

```text
Worker Waiting

↓

Cancellation Requested
```

Expected:

✅ Cancellation handled

✅ No deadlock

---

# Performance Requirements

Support:

```text
100 Documents

500 Documents

1000+ Documents
```

without blocking upload requests.

---

# Acceptance Criteria

✅ InMemoryBackgroundJobQueue created

✅ Implements IBackgroundJobQueue

✅ Uses Channel<Guid>

✅ Thread-safe

✅ FIFO processing order

✅ Supports concurrent producers

✅ Supports concurrent consumers

✅ Supports CancellationToken

✅ Unit tests implemented

✅ Future Hangfire replacement supported

✅ Future Azure Service Bus replacement supported

✅ Future RabbitMQ replacement supported

✅ Infrastructure abstraction maintained

---

# Definition Of Done

The application can:

```text
Upload Document
↓
Create Processing Job
↓
Queue Job
↓
Background Worker
↓
Dequeue Job
↓
Process Job
```

without requiring:

```text
Database

Hangfire

Azure Service Bus

RabbitMQ
```

and without changing application services.

---

# Expected Outcome

At completion of Step 5:

✅ Queue contract has a working implementation

✅ Upload workflow can enqueue jobs

✅ Background workers can dequeue jobs

✅ FIFO processing established

✅ Thread-safe processing supported

✅ Foundation for asynchronous processing established

✅ Future queue migration requires DI registration changes only

✅ Ready for Step 6 – Document Storage Contract

No background worker, OCR processing, extraction processing, or status handling should be implemented in this step.