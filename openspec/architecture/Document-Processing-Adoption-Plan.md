# Bold IDP Server Document Processing Adoption Plan

## 1. Purpose

Define how the reference upload-and-extraction workflow in openspec/.reference should be adapted into the Bold IDP Server solution.

This plan is intentionally implementation-oriented, but it does not introduce production code yet. It is the bridge between the reference demo and the IDP server module boundaries.

## 2. Reference Sources

The following reference files are the primary inputs for this plan:

- [Program.cs](../.reference/Program.cs)
- [Controllers/ClaimIntakeController.cs](../.reference/Controllers/ClaimIntakeController.cs)
- [Models/ReviewFieldInfo.cs](../.reference/Models/ReviewFieldInfo.cs)
- [Models/SensitiveFieldClassifier.cs](../.reference/Models/SensitiveFieldClassifier.cs)
- [Services/AISensitiveFieldClassifier.cs](../.reference/Services/AISensitiveFieldClassifier.cs)
- [Services/AzureOpenAIClientFactory.cs](../.reference/Services/AzureOpenAIClientFactory.cs)
- [Services/BoardPack/BoardPackWorkspaceStore.cs](../.reference/Services/BoardPack/BoardPackWorkspaceStore.cs)

## 3. What the Reference Already Proves

The reference implementation proves these behaviors are feasible:

- multipart document upload from the client application
- per-session or per-user file handling
- deterministic preview URL generation
- document metadata capture at upload time
- extraction row normalization from structured or semi-structured payloads
- confidence scoring and row decoration
- sensitive-field classification after extraction

For the IDP solution, the same behaviors should be expressed through the Clean Architecture layers instead of being embedded directly in a monolithic controller.

## 4. Target IDP Module Shape

The server solution should adopt the following boundaries:

- API layer: upload, status, OCR, extraction, and dashboard endpoints
- Application layer: commands, queries, validators, and orchestration
- Domain layer: document status, extraction result, OCR result, and review row concepts
- Infrastructure layer: file/blob storage abstraction, Syncfusion extraction adapter, and future persistence adapters
- SharedKernel: result, error, paging, correlation, and exception primitives

## 5. Functional Flow

### 5.1 Upload

1. The client posts one document.
2. The API validates size and type.
3. The application layer assigns a document identity.
4. Infrastructure stores the uploaded file through a storage abstraction.
5. The API returns the document identifier and processing links.

### 5.2 Extraction Processing

1. The document is handed to the extraction adapter.
2. Syncfusion Smart Data Extraction is used to inspect the uploaded content.
3. The adapter normalizes extracted fields into a stable server contract.
4. The application layer persists or returns the extraction result.
5. The API exposes the result for UI rendering and review.

### 5.3 Review Row Decoration

The reference controller demonstrates row shaping, confidence handling, and sensitive-field tagging. In the IDP server, those concerns should be split as follows:

- row normalization in application services
- confidence and status mapping in the domain model or mapper
- optional PII/sensitive tagging in a separate policy or enrichment step

## 6. Syncfusion Integration Plan

The Syncfusion integration should be isolated behind an infrastructure interface so it can be replaced or mocked.

### 6.1 Interface Boundary

Keep the application contract centered on `IExtractionProvider` and related abstractions. The Syncfusion package should only appear in infrastructure-specific implementations.

### 6.2 Adapter Responsibilities

The Syncfusion adapter should:

- accept the uploaded file stream or storage reference
- run the Smart Data Extraction workflow
- return a normalized extraction envelope
- preserve confidence values where the library provides them
- emit stable field/value pairs suitable for the client UI

### 6.3 Optional Sensitivity Enrichment

The reference application uses an AI classifier for sensitive-field detection. That behavior is not required for the initial upload/extraction module, but the IDP solution should keep the door open for a future enrichment stage.

## 7. Data Contract Direction

The new server contract should stay close to the existing POC shapes:

- document identifier
- processing status
- OCR result
- extraction result
- dashboard summary

The extraction payload should support:

- field name
- extracted value
- confidence
- source metadata
- page number or region metadata when available

## 8. Security and Multi-Tenancy Rules

The new module must not reintroduce the reference app’s implicit single-user assumptions.

Required rules:

- tenant isolation must be explicit
- document access must be identity-aware
- uploaded content must be validated before processing
- temporary files must be bounded and cleaned up
- extraction errors must not leak raw internal details to the client

## 9. Implementation Phases

### Phase 1 - Contract First

- finalize the request/response DTOs
- finalize status and extraction result shapes
- align API routes with the existing POC contract

### Phase 2 - Storage and Upload

- introduce the upload command and repository abstraction
- persist uploaded files through a storage adapter
- return document identity and status immediately

### Phase 3 - Syncfusion Adapter

- add the Syncfusion Smart Data Extraction adapter
- normalize raw library output into server contracts
- add deterministic test doubles for the adapter

### Phase 4 - Review and Enrichment

- map extraction output into review-friendly rows
- add optional sensitivity tagging if required by the product scope
- add confidence and error handling policies

### Phase 5 - Hardening

- add integration tests
- add contract tests
- add observability and telemetry
- prepare future blob storage and queue integration points

## 10. Acceptance Criteria

The adoption work is ready when:

- the client can upload a document through the IDP server API
- the server can normalize extracted fields from Syncfusion output
- the contract remains stable across status, OCR, and extraction endpoints
- the implementation is isolated behind interfaces and test doubles
- the reference-style behavior has been translated into the IDP solution structure

## 11. Open Decisions

The following items should be confirmed before production implementation:

- supported file types for the first release
- whether OCR and extraction are synchronous or queued
- whether extracted rows include review metadata in the first contract
- whether sensitivity tagging is included in the initial release
- whether storage is local-only for POC or blob-backed for the first production increment
