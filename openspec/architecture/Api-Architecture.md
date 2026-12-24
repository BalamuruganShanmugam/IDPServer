# Bold IDP Server API Architecture

> Historical. Written for the proof of concept. Current routes: `Server-Api-Map.md`. Current behaviour: the leaf specs in `openspec/specs/INDEX.md`.

## 1. Purpose

Define the HTTP API architecture for the Bold IDP Server POC and the foundation that will support future platform endpoints.

## 2. API Design Goals

- provide a simple, deterministic POC contract surface
- keep endpoints stable and easy for the client to consume
- enforce consistent request validation and response shaping
- ensure future versions can be added without breaking the initial contract
- keep the design compatible with .NET 10 and Swagger/OpenAPI tooling

## 3. API Style

### 3.1 REST-Oriented HTTP APIs

The server will expose REST-oriented endpoints over HTTPS.

### 3.2 Versioned Routes

Routes must be versioned from the start.

Recommended shape:

- /api/v1/...

### 3.3 Resource-Centric Contracts

Endpoints should be organized around document and dashboard resources.

### 3.4 Deterministic Responses for POC

The POC endpoints should return predictable outputs to support client-side visualization and testing.

## 4. Required Endpoints

### 4.1 Documents List API

- GET /api/v1/documents

Responsibilities:

- return a deterministic list of document summaries
- support dashboard and client landing views
- remain stable for seeded or in-memory POC data

### 4.2 Upload API

- POST /api/v1/documents/upload

Responsibilities:

- accept PDF upload
- validate file type
- validate file size
- generate a document id
- return ingestion state only, including document status, current stage, and progress
- remain mock-only for the POC while using in-memory persistence for determinism

### 4.3 Processing Status API

- GET /api/v1/documents/{id}/status

Responsibilities:

- return the canonical document lifecycle contract
- expose document status, current stage, progress, confidence, timestamps, and messages
- support polling from the client UI

Canonical response shape:

```json
{
	"documentId": "...",
	"documentName": "...",
	"documentStatus": "Processing",
	"currentStage": "Registered",
	"progress": 5,
	"confidence": 0,
	"startTime": "...",
	"lastUpdated": "...",
	"durationLabel": "10s",
	"messages": []
}
```

### 4.4 OCR Processing API

- GET /api/v1/documents/{id}/ocr

Responsibilities:

- return deterministic mock OCR text, confidence, provider, and timestamp
- provide a shape suitable for UI preview and debugging

### 4.5 Extraction Processing API

- GET /api/v1/documents/{id}/extraction

Responsibilities:

- return deterministic mock extracted fields and raw payload metadata
- provide a shape suitable for visualization and mapping

### 4.6 Dashboard API

- GET /api/v1/dashboard

Responsibilities:

- return aggregate counts and recent document summaries
- provide a simple visualization-friendly payload

## 5. Contract Rules

### 5.1 Request Validation

All incoming requests must be validated before handler execution.

### 5.2 Response Consistency

Responses must use stable field names, stable date formats, and stable numeric semantics.

### 5.3 Error Shape

Errors should be returned in a predictable format with enough detail for the client to handle validation and server failure cases.

### 5.4 Correlation

Responses should support correlation identifiers for traceability.

### 5.5 Idempotency Expectations

Upload behavior should avoid duplicate ambiguity where practical.

## 6. Authentication and Authorization

For the POC, the API architecture should remain compatible with future authentication enforcement.

The architecture should not hard-code a design that prevents future:

- tenant-aware access
- user-aware access
- role-aware authorization
- service-to-service authentication

## 7. Swagger and Documentation

Swagger / OpenAPI should document:

- routes
- request schemas
- response schemas
- status codes
- validation failures
- example payloads

The documentation should support client development without requiring source inspection.

## 8. API Versioning Policy

- major version changes require a new route segment
- non-breaking response additions are preferred over shape changes
- breaking contract changes must be isolated to a new version

## 9. Future API Evolution

The following API groups are expected after the POC:

- document processing orchestration
- review and approval APIs
- tenant and identity APIs
- audit APIs
- reporting APIs
- integration APIs

## 10. Success Criteria

- the client can call the POC endpoints without ambiguity
- response structures are stable enough for visualization work
- the route model can be extended safely as the platform grows
- the API architecture is suitable for .NET 10 implementation using Swagger and MediatR-based handlers
