# Bold IDP Server Solution Architecture

## 1. Purpose

Define the target architecture for the Bold IDP Server foundation scaffold and future POC implementation.

This document establishes the server-side architecture baseline before any OCR or extraction logic is implemented.

## 2. Architecture Intent

The server shall provide a secure, maintainable, contract-first foundation for the POC and future platform capabilities.

The initial target implementation model is:

- ASP.NET Core 10
- Clean Architecture
- MediatR for application orchestration
- FluentValidation for request validation
- Serilog for structured logging
- Swagger / OpenAPI for API discovery
- future PostgreSQL for persistence
- future Azure Blob Storage for document content

## 3. Architecture Goals

- validate the server-side contract and layering model before business logic expands
- keep the POC narrowly focused on document listing, upload, mock processing, OCR response, extraction response, and dashboard response
- preserve tenant-aware and security-aware design from the first scaffold
- make the solution easy to evolve into the later phase 0 and phase 1 scope
- keep implementation aligned with modern .NET 10 conventions

## 4. Design Principles

### 4.1 Clean Separation of Concerns

Presentation, application, domain, and infrastructure responsibilities must remain separated.

### 4.2 Contract First

API contracts must be designed and reviewed before implementation details are added.

### 4.3 Mock-First POC Delivery

The first delivery slice must use deterministic mock behavior rather than production OCR or extraction services.

### 4.4 Security by Default

Authentication, authorization, validation, and logging must be planned into the architecture even if the POC uses limited behavior.

### 4.5 Replaceable Infrastructure

Persistence and object storage must be abstracted so future PostgreSQL and Azure Blob Storage adoption does not require business-layer rewrites.

### 4.6 Observable by Design

The solution must produce structured logs, request correlation, and traceable processing state from the first implementation step.

## 5. System Context

Client

↓

Upload API

↓

Document Service

↓

Mock OCR Service

↓

Mock Extraction Service

↓

Result APIs

↓

Client Visualization

## 6. Target Technical Stack

### 6.1 Runtime

- .NET 10
- ASP.NET Core Web API or Minimal APIs
- OpenAPI generation through Swagger

### 6.2 Application Patterns

- Clean Architecture
- vertical feature-oriented use cases where appropriate
- MediatR request/response handlers
- FluentValidation pipeline behavior

### 6.3 Observability

- Serilog structured logging
- correlation identifiers
- request logging middleware
- health checks as the solution matures

### 6.4 Future Infrastructure

- PostgreSQL for relational persistence
- Azure Blob Storage for document and artifact storage
- optional queue or background processing services later if the scope grows

## 7. Logical Boundaries

### 7.1 Presentation Boundary

Responsible for:

- HTTP transport
- route definitions
- request and response shaping
- OpenAPI exposure
- auth and authorization enforcement at the API edge

### 7.2 Application Boundary

Responsible for:

- use case orchestration
- command and query coordination
- validation
- mapping of business operations to handlers
- mock processing rules for the POC

### 7.3 Domain Boundary

Responsible for:

- domain rules
- stable business concepts
- state transitions
- reusable value objects and entities

### 7.4 Infrastructure Boundary

Responsible for:

- persistence abstractions
- storage abstractions
- logging providers
- external integrations
- future PostgreSQL and Azure Blob Storage adapters

## 8. POC Architecture Boundaries

The POC architecture must support:

- document list retrieval
- upload request handling
- deterministic processing status responses
- mock OCR responses
- mock extraction responses
- dashboard aggregates for client visualization

The POC architecture must not include:

- production OCR provider integration
- production extraction models
- persistent document storage
- workflow orchestration engines
- enterprise integration connectors

## 9. Core Lifecycle Model

The server must use a single lifecycle model across repository, status, classification, extraction, and review flows.

### 9.1 DocumentStatus

- Uploaded
- Processing
- ReviewRequired
- Completed
- Failed

### 9.2 CurrentStage

- Registered
- Queued
- OCRProcessing
- ClassificationProcessing
- ExtractionProcessing
- ValidationRequired
- Completed

### 9.3 Progress Semantics

- Registered = 5%
- Queued = 10%
- OCRProcessing = 25%
- ClassificationProcessing = 50%
- ExtractionProcessing = 75%
- ValidationRequired = 90%
- Completed = 100%

The lifecycle model in [Document Lifecycle Model v1.0](../../docs/architecture/document-lifecycle-model.md) is the source of truth for all future modules.

## 10. Quality Attributes

- availability target: 99.5 percent or higher
- contract stability for the POC endpoints
- predictable mock outputs
- clean upgrade path to persistence and object storage
- testable boundaries and isolated handlers
- maintainable logging and diagnostics

## 11. Success Criteria

- the server can be scaffolded as a .NET 10 solution with the planned architectural layers
- API contracts can be validated without business implementation risk
- mock responses can be used by the client POC reliably
- the architecture can later expand into phase 0 and phase 1 work without rework at the root structure

## 12. Open Decisions

- exact hosting model for the first implementation branch
- whether the first scaffold uses controllers or minimal APIs
- persistence timing for PostgreSQL adoption
- object storage timing for Azure Blob Storage adoption
- background processing strategy for later phases

## 13. Traceability

- source vision: openspec/vision/Product-Vision.md
- POC scope: openspec/poc/POC-Vision.md and openspec/poc/POC-Scope.md
- implementation style: this document and the linked architecture views
- lifecycle model: [Document Lifecycle Model v1.0](../../docs/architecture/document-lifecycle-model.md)
- lifecycle requirements mapping: [Document Lifecycle Traceability Matrix](../../docs/architecture/traceability-matrix.md)
