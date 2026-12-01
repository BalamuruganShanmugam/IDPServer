# S-003A Step 7 - Implement Local Document Storage
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Implement a production-ready local document storage service using the storage contract defined in Step 6.

This implementation will provide physical document persistence and retrieval without requiring cloud storage or external storage providers.

The implementation must support:

```text
Document Upload
↓
Store File
↓
Persist Storage Path
↓
Review Workspace
↓
Open Document
↓
PDF Viewer
```

while maintaining a seamless migration path to:

```text
Azure Blob Storage

Amazon S3

Google Cloud Storage

Network File Storage

Archive Storage
```

without requiring application service changes.

---

# Purpose

Create the first working implementation of:

```text
IDocumentStorageService
```

This implementation becomes the active document storage provider used by:

```text
Upload Workflow

Document Processing

Review Workspace

PDF Viewer

Document Download

Future Batch Upload
```

until cloud storage is introduced.

---

# Architecture

## Dependency Flow

```text
Application Layer
│
├── IDocumentStorageService
│
▼
Infrastructure Layer
│
└── LocalDocumentStorageService
```

Application services depend only on:

```text
IDocumentStorageService
```

Infrastructure provides the current implementation.

---

# Storage Implementation

# LocalDocumentStorageService

## Purpose

Provide local file system storage for uploaded documents.

The service is responsible for:

```text
Save Files

Read Files

Validate Files

Delete Files

Manage Storage Paths
```

The service is NOT responsible for:

```text
Document Status

Job Processing

OCR

Extraction

Classification

Review Workflow
```

---

# Responsibilities

Support:

```text
Document Upload

Document Persistence

Document Retrieval

PDF Viewing

File Validation

File Removal
```

---

# Location

```text
Infrastructure
│
├── Storage
│
│   └── Local
│
│       └── LocalDocumentStorageService.cs
```

---

# Interface

Implements:

```text
IDocumentStorageService
```

---

# Storage Root

Use configurable storage root.

Default:

```text
storage/documents
```

---

# Storage Structure

Files should be stored using:

```text
storage
│
└── documents
    │
    └── YYYY
        │
        └── MM
            │
            └── document-id.ext
```

Example:

```text
storage/documents/2026/10/601060d0.pdf
```

---

# File Naming Rules

Avoid original file names.

Store using:

```text
Guid
```

or

```text
DocumentId
```

Example:

```text
601060d0-6fe6-4026-b794-967b7771355c.pdf
```

Benefits:

✅ Unique

✅ Predictable

✅ Secure

✅ Tenant-ready

---

# SaveAsync

## Purpose

Store uploaded document locally.

Flow:

```text
Upload
↓
SaveAsync
↓
Generate Storage Path
↓
Store File
↓
Return Storage Path
```

---

# Input

```text
IFormFile
```

---

# Output

```text
Storage Path
```

Example:

```text
storage/documents/2026/10/601060d0.pdf
```

---

# Save Requirements

✅ Create directory automatically

✅ Handle duplicate uploads

✅ Preserve extension

✅ Use async file operations

✅ Return storage path

---

# OpenReadAsync

## Purpose

Open stored document stream.

Used by:

```text
Review Workspace

PDF Viewer

Download APIs
```

---

# Input

```text
Storage Path
```

---

# Output

```text
Stream
```

---

# Requirements

✅ Open existing file

✅ Read-only access

✅ Async support

✅ Large file support

---

# ExistsAsync

## Purpose

Validate physical file existence.

Used by:

```text
Review Validation

PDF Viewer

Document Access
```

---

# Output

```text
true

false
```

---

# DeleteAsync

## Purpose

Delete stored file.

Used by:

```text
Document Cleanup

Retention Policies

Future Archive Logic
```

---

# Behavior

If file missing:

```text
No exception
```

Delete operation should complete safely.

---

# File Access Rules

Supported:

```text
PDF

PNG

JPEG

TIFF

DOCX

DOC
```

No file-type restriction in storage service.

---

# Security Rules

Prevent:

```text
Path Traversal

Directory Escape

Invalid Paths
```

Always store files within:

```text
storage/documents
```

---

# Dependency Rules

Allowed:

```text
System.IO

System.IO.Abstractions (optional)

Application Contracts
```

---

Forbidden:

```text
EF Core

SQL Server

Hangfire

Azure Blob SDK

Amazon S3 SDK

RabbitMQ
```

---

# Configuration

Introduce:

```text
StorageOptions
```

Properties:

```csharp
RootPath
```

Default:

```text
storage/documents
```

---

# Folder Structure

Create:

```text
Infrastructure
│
├── Storage
│
│   └── Local
│
│       └── LocalDocumentStorageService.cs

│
├── Options
│
│   └── StorageOptions.cs
```

---

# Namespace Standards

Storage:

```csharp
Bold.IDP.Infrastructure.Storage.Local
```

Options:

```csharp
Bold.IDP.Infrastructure.Options
```

---

# Future Compatibility

This implementation must be replaceable by:

```text
AzureBlobStorageService

AmazonS3StorageService

GoogleCloudStorageService

NetworkFileStorageService
```

without changes to:

```text
UploadService

ReviewWorkspaceService

DocumentProcessingService

BackgroundWorker
```

---

# Product-Ready Design Considerations

The implementation must support:

```text
Single File Upload

Future Batch Upload

Review Workspace

PDF Viewer

Large Documents

Production Deployment
```

---

# Unit Testing Requirements

Create:

```text
LocalDocumentStorageServiceTests
```

---

# Test Scenarios

## Save File

```text
Upload PDF
↓
SaveAsync
```

Expected:

✅ File exists physically

✅ Path returned

---

## Open File

```text
Save File
↓
OpenReadAsync
```

Expected:

✅ Stream returned

✅ Content valid

---

## Exists File

```text
Existing File
```

Expected:

✅ true

---

## Missing File

```text
Non Existing File
```

Expected:

✅ false

---

## Delete File

```text
File Exists
↓
DeleteAsync
```

Expected:

✅ File removed

---

## Delete Missing File

Expected:

✅ No exception

---

# Performance Requirements

Support:

```text
100MB+ Files

1000+ Stored Documents

Concurrent Upload Requests
```

without blocking.

---

# Acceptance Criteria

✅ LocalDocumentStorageService created

✅ Implements IDocumentStorageService

✅ Local file persistence works

✅ Local file retrieval works

✅ File existence validation works

✅ File deletion works

✅ Storage path generation implemented

✅ Directory creation implemented

✅ Async file operations used

✅ Security validations implemented

✅ Unit tests implemented

✅ Future Azure Blob replacement supported

✅ Future Amazon S3 replacement supported

✅ Storage abstraction maintained

---

# Definition Of Done

The application can:

```text
Upload Document
↓
Store File Locally
↓
Persist Storage Path
↓
Retrieve File
↓
Open Stream
↓
Render PDF Viewer
```

without requiring:

```text
Azure Storage

Amazon S3

Cloud Infrastructure
```

and without changing application services.

---

# Expected Outcome

At completion of Step 7:

✅ Storage contract has a working implementation

✅ Upload workflow can persist files

✅ Review Workspace can read files

✅ PDF Viewer document loading is supported

✅ Storage path persistence is enabled

✅ Local development is fully supported

✅ Future cloud migration requires DI registration changes only

✅ Ready for Step 8 – Refactor Upload Workflow

No upload workflow changes, background worker processing, OCR execution, extraction processing, or repository integration should be implemented in this step.