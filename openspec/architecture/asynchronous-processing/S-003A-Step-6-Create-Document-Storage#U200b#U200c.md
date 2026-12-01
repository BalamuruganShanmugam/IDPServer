# S-003A Step 6 - Create Document Storage Contract
## Enterprise Asynchronous Document Processing Foundation

---

# Objective

Establish the document storage abstraction that separates document persistence from document processing workflows.

This step introduces the storage contract used to manage uploaded files independently of the physical storage implementation.

The contract must support both current and future storage providers.

Current:

```text
Local File Storage
```

Future:

```text
Azure Blob Storage

Amazon S3

Network File Share

Google Cloud Storage

Distributed Object Storage
```

without requiring application service modifications.

---

# Purpose

Create the foundational storage abstraction required to support:

```text
Document Upload

Document Persistence

Document Retrieval

Review Workspace

PDF Viewer Integration

File Downloads

Future Archival Storage
```

The storage service becomes the primary mechanism for physical document storage.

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
└── Storage Provider
```

Application services depend only on:

```text
IDocumentStorageService
```

The infrastructure layer provides the implementation.

---

# Contract

# IDocumentStorageService

## Purpose

Provide an abstraction for storing and retrieving document files.

The interface must hide storage implementation details from application services.

---

# Responsibilities

Support:

```text
Save Files

Retrieve Files

Open Read Streams

Validate File Existence

Delete Files

Future Storage Migration
```

---

# Location

```text
Application
│
├── Abstractions
│
│   └── Storage
│
│       └── IDocumentStorageService.cs
```

---

# Interface Definition

```csharp
public interface IDocumentStorageService
{
    Task<string> SaveAsync(
        IFormFile file,
        CancellationToken cancellationToken = default);

    Task<Stream> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string storagePath,
        CancellationToken cancellationToken = default);
}
```

---

# Method Specifications

## SaveAsync

Purpose:

Store an uploaded document.

Used by:

```text
Upload Workflow
```

Flow:

```text
Document Upload
↓
Save File
↓
Return Storage Path
```

---

### Input

```text
IFormFile
```

---

### Output

```text
Storage Path
```

Examples:

```text
storage/documents/2026/10/file.pdf

documents/2026/10/document-id.pdf

azure/blob/path/document.pdf
```

---

## OpenReadAsync

Purpose:

Retrieve file content as a stream.

Used by:

```text
Review Workspace

PDF Viewer

Download APIs
```

Flow:

```text
Document Request
↓
Open Stream
↓
Return Stream
```

---

## ExistsAsync

Purpose:

Verify file exists.

Used by:

```text
Review Validation

Document Access

PDF Loading
```

---

## DeleteAsync

Purpose:

Delete stored document.

Used by:

```text
Future Cleanup

Document Retention Policies

Archive Workflows
```

---

# Storage Responsibilities

The storage contract manages:

```text
Physical Document Storage

File Streams

Storage Location
```

The storage contract does not manage:

```text
Document Status

Processing Jobs

Extraction Results

Review Status
```

Those remain the responsibility of repositories.

---

# Storage Rules

Store:

✅ PDF Files

✅ Image Files

✅ Office Documents

✅ Processing Source Files

---

Do Not Store:

❌ Processing State

❌ Classification Data

❌ Extraction Data

❌ Review Metadata

---

# Dependency Rules

Allowed:

```text
Application Layer

System.IO

ASP.NET Abstractions
```

---

Forbidden:

```text
EF Core

SQL Server

PostgreSQL

Hangfire

Queue Implementations

Review Services
```

---

# File Types

The contract must support:

```text
PDF

DOCX

DOC

PNG

JPEG

TIFF
```

without modification.

---

# Future Compatibility

The following implementations must support this contract without changes.

---

# Current

```text
LocalDocumentStorageService
```

---

# Future

```text
AzureBlobStorageService

AmazonS3StorageService

NetworkFileStorageService

GoogleCloudStorageService
```

---

# Folder Structure

Create:

```text
Application
│
├── Abstractions
│
│   └── Storage
│
│       └── IDocumentStorageService.cs
```

---

# Namespace Standards

```csharp
Bold.IDP.Application.Abstractions.Storage
```

---

# Naming Standards

Use:

```text
IDocumentStorageService
```

Avoid:

```text
IFileStorage

IDocumentStore

IBlobStorage

IStorageProvider
```

Use business terminology.

---

# Usage Example

## Upload Service

```csharp
public sealed class UploadService
{
    private readonly IDocumentStorageService _storage;

    public async Task UploadAsync(...)
    {
        var path =
            await _storage.SaveAsync(file);

        // persist path in Document entity
    }
}
```

---

## Review Workspace

```csharp
public sealed class ReviewWorkspaceService
{
    private readonly IDocumentStorageService _storage;

    public async Task<Stream> OpenAsync(...)
    {
        return await _storage.OpenReadAsync(
            document.StoragePath);
    }
}
```

---

# Product-Ready Design Considerations

The storage contract must support:

```text
Document Upload

Review Workspace

PDF Viewer

Large Files

Future Cloud Storage

Future Archival Storage

Batch Upload
```

without redesign.

---

# File Naming Considerations

Storage implementation may later support:

```text
DocumentId-Based Naming

Hash-Based Naming

Tenant-Based Storage

Versioning
```

The contract must not prevent these future capabilities.

---

# Security Considerations

The contract only manages storage access.

Authentication and authorization remain outside the storage service.

---

# Acceptance Criteria

✅ IDocumentStorageService created

✅ SaveAsync defined

✅ OpenReadAsync defined

✅ ExistsAsync defined

✅ DeleteAsync defined

✅ CancellationToken supported

✅ No infrastructure dependencies

✅ No SQL dependencies

✅ No EF Core dependencies

✅ Future Azure Blob compatibility

✅ Future Amazon S3 compatibility

✅ Storage abstraction established

---

# Definition Of Done

The solution contains:

```text
IDocumentStorageService
```

capable of supporting:

```text
Upload
↓
Store Document
↓
Persist Storage Path
↓
Review Workspace
↓
Open Document
↓
PDF Viewer
```

without requiring future contract changes when migrating to:

```text
Azure Blob Storage

Amazon S3

Network File Share
```

or any other storage provider.

---

# Expected Outcome

At completion of Step 6:

✅ Storage abstraction established

✅ Upload workflow can depend on storage contract

✅ Review Workspace can retrieve documents

✅ PDF Viewer integration path established

✅ Storage implementation remains replaceable

✅ Cloud storage migration supported

✅ Ready for Step 7 – Local Document Storage Implementation

No storage implementation, file saving logic, file retrieval logic, or cloud storage integration should be implemented in this step.