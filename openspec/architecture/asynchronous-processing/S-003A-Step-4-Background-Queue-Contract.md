# S-003A Step 4 - Background Queue Contract
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Establish the background queue abstraction that enables asynchronous document processing without coupling the application to a specific queueing technology.

This step introduces the queue contract that background processing components will use to:

```text
Queue Work

Retrieve Work

Process Work Asynchronously
```

The contract must support both current and future queue implementations.

Current:

```text
In-Memory Queue
```

Future:

```text
Hangfire

Azure Service Bus

RabbitMQ

Amazon SQS

Apache Kafka
```

without requiring application service modifications.

---

# Purpose

Create the foundational queue abstraction required to support:

```text
Document Processing Queue

Background Processing

Asynchronous Workflows

Batch Upload

Distributed Processing
```

The queue contract becomes the primary communication mechanism between:

```text
Upload Workflow

Document Queue

Background Processor
```

---

# Architecture

## Current Workflow

```text
Upload
↓
Save Document
↓
Create Job
↓
Queue Work Item
↓
Return Response
```

---

## Future Workflow

```text
Upload
↓
Queue Work
↓
Background Worker
↓
OCR
↓
Classification
↓
Extraction
↓
Persistence
```

---

# Contract

# IBackgroundJobQueue

## Purpose

Provide a queue abstraction for managing background processing requests.

The interface must hide all queue implementation details from the application layer.

---

# Responsibilities

Support:

```text
Queue Work

Retrieve Work

Manage Processing Order

Support Asynchronous Processing
```

---

# Location

```text
Application
│
├── Abstractions
│
│   └── Queue
│
│       └── IBackgroundJobQueue.cs
```

---

# Interface Definition

```csharp
public interface IBackgroundJobQueue
{
    Task QueueAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<Guid> DequeueAsync(
        CancellationToken cancellationToken);
}
```

---

# Method Specifications

## QueueAsync

Purpose:

Add a processing job to the queue.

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
Save Job
↓
QueueAsync(jobId)
```

---

## DequeueAsync

Purpose:

Retrieve the next available job.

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
Process Job
```

---

# Queue Behavior

The queue must:

✅ Preserve processing order

✅ Support asynchronous processing

✅ Support concurrent producers

✅ Support concurrent consumers

✅ Support future distributed processing

---

# Queue Responsibilities

The queue:

✅ Stores job identifiers

✅ Coordinates processing order

✅ Provides work to processors

---

The queue does not:

❌ Process documents

❌ Manage storage

❌ Persist extraction results

❌ Contain document data

Only:

```text
Job Identifiers
```

are queued.

---

# Domain Relationship

Queue Item:

```text
DocumentProcessingJob.JobId
```

The queue never stores:

```text
Document

Extraction Result

PDF Content

Processing State
```

Those remain in repositories.

---

# Dependency Rules

Allowed:

```text
Application

Domain
```

---

Forbidden:

```text
Infrastructure

Hangfire

RabbitMQ

Azure Service Bus

Kafka

Storage Services
```

---

# Cancellation Support

All operations must support:

```csharp
CancellationToken
```

for future hosting environments.

---

# Future Compatibility

The following implementations must support this contract without changes.

---

# Current

```text
InMemoryBackgroundJobQueue
```

---

# Future

```text
HangfireBackgroundJobQueue

AzureServiceBusQueue

RabbitMqBackgroundQueue

AmazonSqsBackgroundQueue

KafkaBackgroundQueue
```

---

# Dependency Flow

```text
Upload Service
↓
IBackgroundJobQueue
↓
Queue Implementation
```

---

```text
BackgroundDocumentProcessor
↓
IBackgroundJobQueue
↓
Queue Implementation
```

---

# Folder Structure

Create:

```text
Application
│
├── Abstractions
│
│   └── Queue
│
│       └── IBackgroundJobQueue.cs
```

---

# Naming Standards

Use:

```text
IBackgroundJobQueue
```

Avoid:

```text
IQueue

IJobStore

IBackgroundProcessor

IProcessingQueue

IWorkQueue
```

Use business terminology.

---

# Design Principles

The queue contract must:

✅ Hide implementation details

✅ Be storage independent

✅ Be queue technology independent

✅ Enable future distributed processing

✅ Remain infrastructure agnostic

---

# Usage Example

Future Upload Service:

```csharp
public sealed class UploadService
{
    private readonly IBackgroundJobQueue _queue;

    public async Task UploadAsync(...)
    {
        await _queue.QueueAsync(jobId);
    }
}
```

---

Future Background Worker:

```csharp
public sealed class BackgroundDocumentProcessor
{
    private readonly IBackgroundJobQueue _queue;

    protected override async Task ExecuteAsync(...)
    {
        var jobId =
            await _queue.DequeueAsync(
                cancellationToken);

        // process job
    }
}
```

---

# Product-Ready Design Considerations

The queue contract must support:

```text
Single File Upload

Batch Upload

Large Document Processing

Background OCR

Background Extraction

Distributed Workers

Future Scale-Out
```

without requiring interface redesign.

---

# Acceptance Criteria

✅ IBackgroundJobQueue created

✅ QueueAsync method implemented in contract

✅ DequeueAsync method implemented in contract

✅ CancellationToken support included

✅ No infrastructure dependencies

✅ No Hangfire references

✅ No RabbitMQ references

✅ No Azure Service Bus references

✅ Future queue providers supported

✅ Asynchronous processing foundation established

---

# Definition Of Done

The solution contains:

```text
IBackgroundJobQueue
```

capable of supporting:

```text
Upload
↓
Queue Work
↓
Background Processing
↓
Review Workflow
↓
Batch Upload
```

without requiring future contract changes when migrating to:

```text
Hangfire

Azure Service Bus

RabbitMQ

Kafka
```

or any other queue provider.

---

# Expected Outcome

At completion of Step 4:

✅ Queue abstraction established

✅ Upload workflow can enqueue work

✅ Background workers can dequeue work

✅ Queue implementation remains replaceable

✅ Infrastructure remains hidden from application services

✅ Ready for Step 5 - In-Memory Background Queue Implementation

No queue implementation, background worker, or processing logic should be created in this step.