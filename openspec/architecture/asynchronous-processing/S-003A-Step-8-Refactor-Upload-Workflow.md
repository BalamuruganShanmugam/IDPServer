# S-003A Step 8 - Refactor Upload Workflow
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Refactor the existing document upload workflow to support a fully asynchronous processing model.

The upload request must no longer execute:

```text
OCR

Classification

Extraction

Extraction Persistence

Review Workspace Preparation
```

during the HTTP request lifecycle.

Instead, the upload workflow becomes responsible for:

```text
Save File
↓
Create Document
↓
Create Processing Job
↓
Persist Data
↓
Queue Job
↓
Return Immediately
```

Actual processing will be performed later by the background processor.

This architecture enables:

```text
Large Document Uploads

Future Batch Upload

Background Processing

Scalable Processing

Distributed Workers

Cloud Processing
```

without blocking upload requests.

---

# Current Workflow

Current implementation:

```text
Upload
↓
OCR
↓
Classification
↓
Extraction
↓
Persistence
↓
Return Response
```

Problems:

```text
Long Running Requests

Frontend Timeout

Poor User Experience

Resource Blocking

No Batch Upload Support

No Scalable Processing
```

---

# Target Workflow

Required workflow:

```text
Upload
↓
Validate File
↓
Save File
↓
Create Document
↓
Persist Document
↓
Create Processing Job
↓
Persist Job
↓
Queue Job
↓
Return Success Response
```

Background Processing:

```text
Queue
↓
Background Worker
↓
OCR
↓
Classification
↓
Extraction
↓
Review Required
```

---

# Architecture

## Dependencies

Upload workflow must use only:

```text
IDocumentStorageService

IDocumentRepository

IProcessingJobRepository

IBackgroundJobQueue
```

Use abstractions only.

No direct infrastructure access.

---

# Upload Workflow Responsibilities

Support:

```text
File Validation

File Storage

Document Registration

Processing Job Registration

Queue Submission

Immediate Response
```

---

# Upload Workflow Steps

---

# Step 1 - Validate File

Validate:

```text
File Exists

Valid Extension

Valid ContentType

Valid Size
```

Supported:

```text
PDF

PNG

JPEG

TIFF

DOCX

DOC
```

---

# Step 2 - Save File

Use:

```csharp
IDocumentStorageService.SaveAsync()
```

Input:

```text
IFormFile
```

Output:

```text
StoragePath
```

Example:

```text
storage/documents/2026/10/601060d0.pdf
```

---

# Step 3 - Create Document

Create:

```csharp
Document
```

Populate:

```text
Id

FileName

StoragePath

ContentType

FileSize

Status

CurrentStage

Progress

CreatedAtUtc
```

---

# Initial Document State

Status:

```text
Processing
```

---

CurrentStage:

```text
Queued
```

---

Progress:

```text
0
```

---

CreatedAtUtc:

```text
UTC Timestamp
```

---

# Step 4 - Persist Document

Use:

```csharp
IDocumentRepository.SaveAsync()
```

Purpose:

```text
Repository Visibility

Review Tracking

Future Batch Support

Status Tracking
```

---

# Step 5 - Create Processing Job

Create:

```csharp
DocumentProcessingJob
```

Populate:

```text
JobId

DocumentId

Status

CurrentStage

Progress

CreatedAtUtc
```

---

# Initial Job State

Status:

```text
Queued
```

---

CurrentStage:

```text
Queued
```

---

Progress:

```text
0
```

---

# Step 6 - Persist Processing Job

Use:

```csharp
IProcessingJobRepository.SaveAsync()
```

Purpose:

```text
Queue Processing

Future Monitoring

Status Tracking
```

---

# Step 7 - Queue Job

Use:

```csharp
IBackgroundJobQueue.QueueAsync()
```

Input:

```text
JobId
```

Purpose:

```text
Schedule Background Processing
```

---

# Step 8 - Return Success Response

Do not execute:

```text
OCR

Classification

Extraction
```

Return immediately.

---

# Upload Response Contract

## Success Response

```json
{
  "documentId": "601060d0-6fe6-4026-b794-967b7771355c",
  "status": "Queued",
  "currentStage": "Queued",
  "progress": 0
}
```

---

# Expected Upload Duration

Target:

```text
Less than 2 seconds
```

independent of:

```text
OCR Duration

Extraction Duration

Document Size
```

---

# Upload Failure Handling

---

## File Storage Failure

Stop processing.

Do not:

```text
Create Document

Create Job

Queue Processing
```

---

## Document Save Failure

Stop processing.

Do not:

```text
Create Processing Job

Queue Processing
```

---

## Job Save Failure

Stop processing.

Do not:

```text
Queue Processing
```

---

## Queue Failure

Document remains registered.

Job remains registered.

Failure is logged.

No file deletion required.

---

# Logging Requirements

Log:

```text
Upload Started

File Stored

Document Created

Document Saved

Processing Job Created

Processing Job Saved

Job Queued

Response Returned
```

Include:

```text
DocumentId

JobId

FileName
```

---

# Repository Expectations

Immediately after upload:

Repository should display:

```text
InsuranceClaim.pdf

Processing

Queued

0%
```

before background processing starts.

---

# Review Workspace Expectations

If user opens document immediately:

Render:

```text
Document Processing

Current Stage:
Queued

Progress:
0%
```

Do not show errors.

Do not fail loading.

---

# Dependency Rules

Allowed:

```text
Application Services

Domain Models

Repository Contracts

Storage Contract

Queue Contract
```

---

Forbidden:

```text
OCR Services

Extraction Services

Classification Services

Background Worker Implementation

Repository Implementations

Storage Implementations

Queue Implementations
```

Everything must use abstractions.

---

# Folder Structure

Update existing upload workflow service.

Examples:

```text
Application
│
├── Services
│
│   └── UploadService.cs
```

or existing upload orchestration component.

---

# Product-Ready Design Considerations

The upload workflow must support:

```text
Single Upload

Future Batch Upload

Large Documents

Cloud Storage

Distributed Processing

Future Multi-Tenant Processing
```

without redesign.

---

# Unit Testing Requirements

Create tests for:

```text
File Validation

File Storage

Document Creation

Document Persistence

Processing Job Creation

Processing Job Persistence

Queue Submission

Success Response

Failure Scenarios
```

---

# Verification Scenarios

## Scenario 1

Upload:

```text
InsuranceClaim.pdf
```

Expected:

✅ File saved

✅ Document saved

✅ Job saved

✅ Job queued

✅ Immediate response

---

## Scenario 2

Upload 5 files sequentially.

Expected:

✅ 5 documents

✅ 5 jobs

✅ 5 queued items

---

## Scenario 3

Large PDF Upload.

Expected:

✅ Fast response

✅ No extraction timeout

✅ No OCR delay

---

## Scenario 4

Repository Check

Expected:

```text
Processing

Queued

0%
```

visible immediately.

---

# Acceptance Criteria

✅ Upload workflow refactored

✅ File saved through storage abstraction

✅ Document created

✅ Document persisted

✅ Processing job created

✅ Processing job persisted

✅ Job queued

✅ Immediate response returned

✅ No OCR execution during upload

✅ No extraction execution during upload

✅ No classification execution during upload

✅ Repository visibility enabled

✅ Review Workspace supported

✅ Future Batch Upload ready

✅ Upload timeout eliminated

---

# Definition Of Done

The application can:

```text
Upload Document
↓
Validate File
↓
Save File
↓
Create Document
↓
Persist Document
↓
Create Processing Job
↓
Persist Processing Job
↓
Queue Job
↓
Return Immediately
```

without executing:

```text
OCR

Classification

Extraction
```

inside the upload request.

---

# Expected Outcome

At completion of Step 8:

✅ Upload is asynchronous

✅ Files are persisted

✅ Documents are registered

✅ Jobs are registered

✅ Jobs are queued

✅ Upload response is immediate

✅ Repository can display processing documents

✅ Review Workspace can handle processing state

✅ Timeout issue resolved

✅ Ready for Step 9 – BackgroundDocumentProcessor

The solution now has a complete enterprise-grade asynchronous ingestion pipeline ready for background document processing.