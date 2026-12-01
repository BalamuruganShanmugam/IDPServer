# S-003A Step 10 - Create Status Tracking APIs
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Implement enterprise-grade status tracking APIs that allow clients to monitor document processing progress throughout the asynchronous processing lifecycle.

These APIs provide the foundation for:

```text
Upload Status Tracking

Processing Monitoring

Repository Auto Refresh

Batch Upload Monitoring

Review Readiness Detection

Workflow Visibility
```

without exposing internal processing implementation details.

---

# Purpose

Create dedicated APIs for:

```text
Document Status Tracking

Processing Progress Tracking
```

These APIs become the primary mechanism for:

```text
Upload Page Status

Repository Status

Review Workspace Availability

Future Batch Monitoring

Real-Time Processing Visibility
```

---

# Architecture

## Current Workflow

```text
Upload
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
ReviewRequired
```

---

## Monitoring Workflow

```text
Client
↓
Status API
↓
Repository
↓
Document
↓
Processing Job
↓
Current Status
```

---

# API 1 - Document Status API

## Purpose

Provide high-level document processing status.

Used by:

```text
Upload Page

Repository

Review Workspace

Status Dashboard

Future Batch View
```

---

# Endpoint

```http
GET /api/v1/documents/{documentId}/status
```

---

# Response Contract

```json
{
  "documentId": "601060d0-6fe6-4026-b794-967b7771355c",
  "status": "Processing",
  "currentStage": "ExtractionProcessing",
  "progress": 75,
  "lastUpdated": "2026-10-19T10:30:00Z"
}
```

---

# Response Properties

## documentId

```text
Unique document identifier
```

---

## status

Business workflow state.

Supported values:

```text
Queued

Processing

ReviewRequired

Approved

Completed

Failed
```

---

## currentStage

Technical processing stage.

Supported values:

```text
Queued

OCRProcessing

ClassificationProcessing

ExtractionProcessing

ExtractionCompleted

ReviewRequired

Failed
```

---

## progress

Range:

```text
0-100
```

---

## lastUpdated

UTC timestamp indicating latest processing update.

---

# HTTP Status Codes

## Success

```http
200 OK
```

---

## Document Not Found

```http
404 Not Found
```

---

## Invalid Identifier

```http
400 Bad Request
```

---

# API 2 - Processing Progress API

## Purpose

Provide detailed processing job tracking information.

Used by:

```text
Processing Monitor

Operations Dashboard

Future Batch Upload Tracking

Diagnostics
```

---

# Endpoint

```http
GET /api/v1/processing/jobs/{jobId}/progress
```

---

# Response Contract

```json
{
  "jobId": "7de4ec91-08e7-47d3-a34b-30d92f876a12",
  "documentId": "601060d0-6fe6-4026-b794-967b7771355c",
  "status": "Processing",
  "currentStage": "ClassificationProcessing",
  "progress": 50,
  "createdAtUtc": "2026-10-19T09:00:00Z",
  "lastUpdatedUtc": "2026-10-19T09:05:00Z"
}
```

---

# Response Properties

## jobId

Unique processing job identifier.

---

## documentId

Associated document identifier.

---

## status

Supported values:

```text
Queued

Processing

Completed

Failed
```

---

## currentStage

Current execution phase.

Examples:

```text
OCRProcessing

ClassificationProcessing

ExtractionProcessing

ReviewRequired
```

---

## progress

Range:

```text
0-100
```

---

## createdAtUtc

Processing job creation timestamp.

---

## lastUpdatedUtc

Latest processing update timestamp.

---

# Data Sources

Status APIs must use:

```text
IDocumentRepository

IProcessingJobRepository
```

Only.

Do not access:

```text
Queue Implementation

Storage Implementation

Background Worker Internals
```

---

# Status Mapping

## Repository Data

Document:

```text
Status

CurrentStage

Progress
```

becomes:

```json
{
  "status": "...",
  "currentStage": "...",
  "progress": ...
}
```

---

## Processing Job Data

Processing Job:

```text
Status

CurrentStage

Progress
```

becomes:

```json
{
  "status": "...",
  "currentStage": "...",
  "progress": ...
}
```

---

# Lifecycle Mapping

## Queued

```json
{
  "status": "Processing",
  "currentStage": "Queued",
  "progress": 0
}
```

---

## OCR

```json
{
  "status": "Processing",
  "currentStage": "OCRProcessing",
  "progress": 25
}
```

---

## Classification

```json
{
  "status": "Processing",
  "currentStage": "ClassificationProcessing",
  "progress": 50
}
```

---

## Extraction

```json
{
  "status": "Processing",
  "currentStage": "ExtractionProcessing",
  "progress": 75
}
```

---

## Review Required

```json
{
  "status": "ReviewRequired",
  "currentStage": "ExtractionCompleted",
  "progress": 100
}
```

---

## Failed

```json
{
  "status": "Failed",
  "currentStage": "Failed",
  "progress": 75
}
```

---

# Repository Expectations

Repository Screen polling:

```text
Every 5 Seconds
```

Expected:

```text
Queued
↓
OCRProcessing
↓
ClassificationProcessing
↓
ExtractionProcessing
↓
ReviewRequired
```

without page refresh.

---

# Upload Page Expectations

After upload:

```text
Document Uploaded
```

↓

Call:

```http
GET /api/v1/documents/{documentId}/status
```

↓

Display:

```text
Processing

Current Stage

Progress
```

---

# Review Workspace Expectations

If:

```text
Progress < 100
```

Display:

```text
Document Processing

Current Stage

Progress
```

---

If:

```text
ReviewRequired
```

Display:

```text
PDF Viewer

Extracted Data

Validation Experience
```

---

# Controller Structure

Create:

```text
Api
│
├── Controllers
│
│   ├── DocumentStatusController.cs
│   └── ProcessingStatusController.cs
```

---

# Namespace Standards

```csharp
Bold.IDP.Api.Controllers
```

---

# DTO Structure

Create:

```text
DocumentStatusDto

ProcessingJobProgressDto
```

---

# Location

```text
Application
│
├── DTOs
│
│   ├── DocumentStatusDto.cs
│   └── ProcessingJobProgressDto.cs
```

---

# Logging Requirements

Log:

```text
Status Requested

Progress Requested

Document Not Found

Job Not Found
```

Include:

```text
DocumentId

JobId
```

---

# Product-Ready Design Considerations

Must support:

```text
Single Upload

Future Batch Upload

Repository Monitoring

Operations Dashboard

Background Processing Visibility

Real-Time Client Polling
```

without redesign.

---

# Security Considerations

Validate:

```text
Document Exists

Job Exists
```

before returning data.

Do not expose:

```text
Storage Paths

Internal Queue Details

Processing Implementation Details
```

---

# Unit Testing Requirements

Create:

```text
DocumentStatusControllerTests

ProcessingStatusControllerTests
```

Validate:

---

## Document Status

```text
Existing Document
```

Expected:

✅ Status Returned

---

## Missing Document

Expected:

✅ 404 Returned

---

## Processing Progress

```text
Existing Job
```

Expected:

✅ Progress Returned

---

## Missing Job

Expected:

✅ 404 Returned

---

# Acceptance Criteria

✅ Document Status API created

✅ Processing Progress API created

✅ DTOs created

✅ Repository-backed status retrieval

✅ Progress tracking supported

✅ Status mapping implemented

✅ Proper HTTP status codes implemented

✅ Logging implemented

✅ Secure responses

✅ Polling support enabled

✅ Unit tests implemented

✅ Future Batch Upload monitoring supported

✅ Enterprise monitoring foundation established

---

# Definition Of Done

The application can:

```text
Upload Document
↓
Create Processing Job
↓
Background Processing
↓
Status API
↓
Track Progress
↓
ReviewRequired
```

while allowing:

```text
Upload Page

Repository

Review Workspace

Future Batch Upload
```

to monitor processing progress.

---

# Expected Outcome

At completion of Step 10:

✅ Clients can track document status

✅ Clients can track processing progress

✅ Repository auto-refresh becomes possible

✅ Upload progress monitoring becomes possible

✅ Review readiness detection becomes possible

✅ Future batch status monitoring becomes possible

✅ Enterprise-grade processing