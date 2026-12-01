# S-003A Step 9 - Implement BackgroundDocumentProcessor
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Implement the enterprise-grade background processing engine responsible for executing document processing jobs asynchronously.

This component is the heart of the asynchronous IDP architecture and is responsible for:

```text
Queue Consumption

OCR Processing

Document Classification

Data Extraction

Result Persistence

Status Updates

Progress Tracking
```

The BackgroundDocumentProcessor must execute independently from the upload workflow.

---

# Purpose

Create the background processing service responsible for turning queued documents into review-ready documents.

Workflow:

```text
Upload
↓
Save File
↓
Create Job
↓
Queue Job
↓
Return Response

Background Worker
↓
OCR
↓
Classification
↓
Extraction
↓
Persist Results
↓
Needs Review
```

---

# Current State

After Step 8 we have:

```text
Document Saved

Processing Job Created

Job Queued
```

but no component actually processes the job.

---

# Target State

A continuously running worker performs:

```text
Read Job From Queue
↓
Load Document
↓
OCR
↓
Classification
↓
Extraction
↓
Persist Results
↓
Update Status
```

without user interaction.

---

# Architecture

## Component

Create:

```text
BackgroundDocumentProcessor
```

---

# Responsibilities

Support:

```text
Continuous Queue Listening

Document Processing

Progress Tracking

Error Handling

Retry Support

Status Updates
```

---

# Location

```text
Application
│
├── Processing
│
│   └── BackgroundDocumentProcessor.cs
```

---

# Service Type

Implement:

```csharp
BackgroundService
```

from:

```csharp
Microsoft.Extensions.Hosting
```

Purpose:

```text
Continuous Processing

Application Lifetime Integration

Graceful Shutdown
```

---

# Dependencies

Use only abstractions:

```text
IDocumentRepository

IProcessingJobRepository

IDocumentStorageService

IBackgroundJobQueue
```

and existing processing services.

---

# Processing Dependencies

Use existing services already implemented in the solution.

Examples:

```text
OCR Service

Classification Service

Extraction Service

Extraction Persistence Service
```

Do not rewrite OCR or extraction logic.

Reuse existing implementation.

---

# Processing Lifecycle

## Stage 1

Queued

```text
Status:
Processing

CurrentStage:
Queued

Progress:
0
```

---

## Stage 2

OCR Processing

```text
Status:
Processing

CurrentStage:
OCRProcessing

Progress:
25
```

Execute:

```text
OCR Service
```

---

## Stage 3

Classification Processing

```text
Status:
Processing

CurrentStage:
ClassificationProcessing

Progress:
50
```

Execute:

```text
Classification Service
```

---

## Stage 4

Extraction Processing

```text
Status:
Processing

CurrentStage:
ExtractionProcessing

Progress:
75
```

Execute:

```text
Extraction Service
```

---

## Stage 5

Persistence

Persist:

```text
Classification Result

Extraction Result

Field Metadata

Location Metadata

Review Workspace Data
```

---

## Stage 6

Review Required

```text
Status:
ReviewRequired

CurrentStage:
ExtractionCompleted

Progress:
100
```

Processing complete.

---

# Queue Consumption

Use:

```csharp
IBackgroundJobQueue.DequeueAsync()
```

The worker continuously waits for jobs.

Flow:

```text
Wait
↓
Receive JobId
↓
Load Job
↓
Process Document
```

---

# Job Retrieval

Use:

```csharp
IProcessingJobRepository.GetAsync()
```

Retrieve:

```text
Job

DocumentId
```

---

# Document Retrieval

Use:

```csharp
IDocumentRepository.GetAsync()
```

Retrieve:

```text
Document
```

---

# Document Content Retrieval

Use:

```csharp
IDocumentStorageService.OpenReadAsync()
```

Retrieve:

```text
PDF Stream

Image Stream

Document Stream
```

for processing.

---

# Status Updates

The processor is responsible for updating:

```text
Document Status

Document Stage

Document Progress

Job Status

Job Progress
```

throughout the lifecycle.

---

# Progress Tracking

Standardized progress:

```text
Queued                    0%

OCRProcessing            25%

Classification          50%

Extraction              75%

ReviewRequired         100%
```

---

# Error Handling

Any exception during processing:

```text
Document Status = Failed

Job Status = Failed

Progress remains unchanged
```

---

# Failure State

Document:

```text
Status:
Failed
```

Job:

```text
Status:
Failed
```

Stage:

```text
Failed
```

---

# Logging Requirements

Log:

```text
Processing Started

OCR Started

OCR Completed

Classification Started

Classification Completed

Extraction Started

Extraction Completed

Persistence Completed

Review Required

Processing Failed
```

Include:

```text
DocumentId

JobId

CurrentStage
```

---

# Retry Support

Initial implementation:

```text
Single Attempt
```

No automatic retry.

Future enhancement:

```text
Retry Count

Retry Queue

Dead Letter Queue
```

---

# Repository Expectations

Immediately after upload:

```text
Processing
Queued
0%
```

---

While processing:

```text
Processing
OCRProcessing
25%
```

---

Later:

```text
Processing
ClassificationProcessing
50%
```

---

Later:

```text
Processing
ExtractionProcessing
75%
```

---

Completed:

```text
ReviewRequired
ExtractionCompleted
100%
```

---

# Review Workspace Expectations

When:

```text
ReviewRequired
```

Review Workspace should:

✅ Open PDF

✅ Load Extraction Fields

✅ Display Confidence Scores

✅ Support Highlight Metadata

---

# Processing Rules

The worker must not:

```text
Modify Review Data

Approve Documents

Reject Documents

Change User Data
```

Only prepare documents for review.

---

# Dependency Rules

Allowed:

```text
Repositories

Queue Contract

Storage Contract

OCR Services

Classification Services

Extraction Services
```

---

Forbidden:

```text
Controllers

UI Components

React APIs

Browser APIs
```

---

# Folder Structure

Create:

```text
Application
│
├── Processing
│
│   └── BackgroundDocumentProcessor.cs
```

---

# Namespace Standards

```csharp
Bold.IDP.Application.Processing
```

---

# Product-Ready Design Considerations

Must support:

```text
Single Upload

Batch Upload

Large Documents

Future Distributed Workers

Future Queue Scaling

Future Elastic Processing
```

without redesign.

---

# Unit Testing Requirements

Create:

```text
BackgroundDocumentProcessorTests
```

Validate:

---

## Queue Processing

```text
Job Queued
↓
Job Dequeued
```

Expected:

✅ Job Processing Started

---

## OCR Stage

Expected:

✅ Progress Updated To 25

---

## Classification Stage

Expected:

✅ Progress Updated To 50

---

## Extraction Stage

Expected:

✅ Progress Updated To 75

---

## Completion

Expected:

✅ ReviewRequired

✅ Progress 100

---

## Failure

Expected:

✅ Status Failed

✅ Error Logged

---

# Acceptance Criteria

✅ BackgroundDocumentProcessor created

✅ Implements BackgroundService

✅ Consumes queue

✅ Loads processing jobs

✅ Loads documents

✅ Loads file streams

✅ Executes OCR

✅ Executes Classification

✅ Executes Extraction

✅ Persists results

✅ Updates document status

✅ Updates job status

✅ Tracks progress

✅ Handles failures

✅ Logs all processing stages

✅ ReviewRequired state supported

✅ Future batch upload ready

✅ Enterprise processing workflow established

---

# Definition Of Done

The application can:

```text
Upload Document
↓
Create Job
↓
Queue Job

Background Worker
↓
OCR
↓
Classification
↓
Extraction
↓
Persist Results
↓
ReviewRequired
```

without requiring user actions.

---

# Expected Outcome

At completion of Step 9:

✅ Queue processing works

✅ Documents process automatically

✅ OCR executes asynchronously

✅ Classification executes asynchronously

✅ Extraction executes asynchronously

✅ Review-ready documents generated

✅ Upload timeout issue permanently resolved

✅ Repository shows live processing status

✅ Review Workspace receives completed extraction data

✅ Ready for Step 10 – Status Tracking APIs

The Enterprise IDP platform now has a complete asynchronous processing engine capable of supporting large-scale document processing and future batch upload workflows.