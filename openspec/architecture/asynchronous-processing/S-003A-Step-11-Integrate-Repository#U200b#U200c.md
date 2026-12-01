# S-003A Step 11 - Integrate Repository & Review Workspace Lifecycle
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Integrate the asynchronous document processing lifecycle with the Repository experience and Review Workspace experience.

This step ensures that document processing states are consistently reflected across:

```text
Repository

Review Workspace

Status APIs

Background Processing

Document Lifecycle
```

The Repository and Review Workspace become lifecycle-aware and automatically react to document processing state changes.

---

# Purpose

Implement enterprise-grade lifecycle synchronization between:

```text
Background Processing

Repository

Review Workspace
```

so that users always see the correct processing state and available actions.

---

# Current State

After Step 10:

✅ Upload Workflow

✅ Background Processing

✅ Status APIs

✅ Progress Tracking

are implemented.

However:

```text
Repository awareness

Review Workspace awareness

Lifecycle synchronization
```

are not yet fully integrated.

---

# Target State

Document lifecycle becomes:

```text
Upload
↓
Queued
↓
OCRProcessing
↓
ClassificationProcessing
↓
ExtractionProcessing
↓
ReviewRequired
↓
InReview
↓
Approved
↓
Completed
```

and all client experiences react appropriately.

---

# Scope

Implement:

```text
Processing States

ReviewRequired Transition

Status Synchronization
```

across:

```text
Repository

Review Workspace

Status Endpoints
```

---

# Repository Lifecycle Integration

## Purpose

Display accurate document status in the repository.

The repository becomes the primary monitoring view for document processing.

---

# Repository States

Support:

```text
Queued

Processing

ReviewRequired

InReview

Approved

Completed

Failed
```

---

# Repository Display Rules

## Queued

Display:

```text
Queued

0%
```

Actions:

```text
View Status
```

Disable:

```text
Open Review
```

---

## OCR Processing

Display:

```text
Processing

OCR Processing

25%
```

Actions:

```text
View Status
```

Disable:

```text
Open Review
```

---

## Classification Processing

Display:

```text
Processing

Classification Processing

50%
```

Actions:

```text
View Status
```

Disable:

```text
Open Review
```

---

## Extraction Processing

Display:

```text
Processing

Extraction Processing

75%
```

Actions:

```text
View Status
```

Disable:

```text
Open Review
```

---

## Review Required

Display:

```text
Needs Review

100%
```

Actions:

```text
Open Review
```

Enable:

✅ Review Workspace Access

---

## Failed

Display:

```text
Failed
```

Actions:

```text
Retry (Future)

View Details
```

---

# Repository Synchronization

Repository must reflect:

```text
Document Status

Current Stage

Progress
```

from:

```text
Document Repository

Status APIs
```

Only.

---

# Polling Requirements

Repository should poll:

```http
GET /documents
```

or

```http
GET /documents/{id}/status
```

every:

```text
5 seconds
```

while processing.

---

# Review Workspace Lifecycle Integration

## Purpose

Prevent users from entering review mode before document processing completes.

---

# Workspace Entry Rules

---

## Queued

Display:

```text
Document Processing

Current Status:
Queued

Progress:
0%
```

Do not load:

```text
PDF Viewer

Extraction Fields
```

---

## OCR Processing

Display:

```text
Document Processing

OCR In Progress

Progress:
25%
```

---

## Classification Processing

Display:

```text
Document Processing

Classifying Document

Progress:
50%
```

---

## Extraction Processing

Display:

```text
Document Processing

Extracting Data

Progress:
75%
```

---

## Failed

Display:

```text
Document Processing Failed

Please retry later.
```

Hide:

```text
Viewer

Extraction Data
```

---

## ReviewRequired

Enable:

```text
PDF Viewer

Extracted Data

Highlight Navigation

Review Actions
```

Load full workspace.

---

# ReviewRequired Transition

## Purpose

Automatically transition documents from processing to review-ready.

---

# Transition Rule

BackgroundDocumentProcessor completes:

```text
OCR
↓
Classification
↓
Extraction
↓
Persistence
```

Then:

Document:

```text
Status = ReviewRequired

CurrentStage = ExtractionCompleted

Progress = 100
```

Job:

```text
Status = Completed

Progress = 100
```

---

# Repository Behavior

Immediately after transition:

```text
Needs Review
```

appears in repository.

---

# Review Menu Behavior

Document becomes selectable from:

```text
Repository

Review Queue (Future)
```

---

# Review Workspace Availability

Only when:

```text
Status == ReviewRequired
```

should:

```text
PDF Viewer

Field Validation

Highlight Navigation
```

be enabled.

---

# Status Synchronization

## Purpose

Ensure all experiences consume the same lifecycle state.

---

# Source Of Truth

Status always comes from:

```text
Document Repository
```

Never:

```text
Frontend Memory

Client State

PDF Viewer State
```

---

# Synchronization Targets

Repository

↓

Review Workspace

↓

Status API

↓

Future Batch Dashboard

---

# Status Mapping

Document Entity:

```text
Status

CurrentStage

Progress
```

must map identically to:

```text
Repository

Status API

Review Workspace
```

---

# Example

Document:

```json
{
  "status":"Processing",
  "currentStage":"ExtractionProcessing",
  "progress":75
}
```

Repository:

```text
Extraction Processing

75%
```

Review Workspace:

```text
Extracting Data

75%
```

Status API:

```json
{
  "status":"Processing",
  "currentStage":"ExtractionProcessing",
  "progress":75
}
```

---

# Lifecycle DTO

Create:

```text
DocumentLifecycleDto
```

Purpose:

Single lifecycle representation.

---

# Location

```text
Application
│
├── DTOs
│
│   └── DocumentLifecycleDto.cs
```

---

# DTO Properties

```csharp
DocumentId

Status

CurrentStage

Progress

LastUpdatedUtc
```

---

# Repository Service Integration

Repository queries should populate:

```text
Status

CurrentStage

Progress
```

from:

```text
IDocumentRepository
```

---

# Review Workspace Integration

Workspace initialization must validate:

```text
Document Status
```

before rendering.

---

# Logging Requirements

Log:

```text
Lifecycle State Changed

ReviewRequired Entered

Repository Status Updated

Review Workspace Accessed
```

Include:

```text
DocumentId

Status

CurrentStage
```

---

# Product-Ready Design Considerations

Must support:

```text
Single Upload

Future Batch Upload

Large Processing Volumes

Multiple Concurrent Documents

Distributed Processing

Future Real-Time Notifications
```

without redesign.

---

# Unit Testing Requirements

Create:

```text
DocumentLifecycleTests

RepositoryLifecycleTests

ReviewWorkspaceLifecycleTests
```

---

# Test Scenarios

## Queued

Expected:

✅ Repository shows Queued

✅ Review blocked

---

## Processing

Expected:

✅ Repository shows progress

✅ Review blocked

---

## ReviewRequired

Expected:

✅ Repository enables review

✅ Workspace loads

✅ PDF Viewer available

---

## Failed

Expected:

✅ Repository shows failed

✅ Workspace blocked

---

# Acceptance Criteria

✅ Repository lifecycle integration implemented

✅ Review Workspace lifecycle integration implemented

✅ Processing state rendering implemented

✅ ReviewRequired transition implemented

✅ Status synchronization implemented

✅ Lifecycle DTO created

✅ Repository polling supported

✅ Review access controlled

✅ Failed state supported

✅ Unit tests implemented

✅ Future batch upload lifecycle compatible

✅ Enterprise workflow consistency established

---

# Definition Of Done

The application supports:

```text
Upload
↓
Processing
↓
Repository Status Updates
↓
ReviewRequired
↓
Review Workspace Available
↓
Validation Workflow
```

with a single synchronized lifecycle model.

---

# Expected Outcome

At completion of Step 11:

✅ Repository accurately reflects processing state

✅ Review Workspace only opens review-ready documents

✅ Lifecycle transitions are visible to users

✅ Status synchronization is established

✅ Processing documents are protected from premature review

✅ Future review queue support 