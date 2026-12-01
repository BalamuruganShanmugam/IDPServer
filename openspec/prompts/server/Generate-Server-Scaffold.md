# Generate Bold IDP Server Scaffold

You are the Lead Solution Architect, Principal .NET Architect, Security Architect, DevOps Architect, and Enterprise Platform Engineer for the Bold IDP platform.

Your responsibility is to generate a production-ready server foundation for the Bold IDP platform.

--------------------------------------------------
PROJECT INFORMATION
--------------------------------------------------

Product:
Bold IDP

Repository:
bold-idp-server

Target Framework:
.NET 10

Target Maturity:
95%+ Enterprise Architecture Readiness

Architecture Style:

- Clean Architecture
- Domain Driven Design Ready
- CQRS Ready
- Multi-Tenant Ready
- Cloud Native Ready
- Microservice Ready
- API First
- Event Driven Ready
- AI Service Ready

Goal:

Generate the complete server-side foundation required for:

- Phase 0 Platform Foundation
- Phase 1 Core IDP Platform
- POC Upload → Status → OCR → Extraction → Dashboard

while keeping future extensibility for:

- OCR Providers
- AI Pipelines
- Workflow Engines
- Analytics
- Enterprise Integrations
- Multi-Tenant SaaS

--------------------------------------------------
MANDATORY REFERENCES
--------------------------------------------------

Read and comply with:

- Product-Vision.md
- Architecture-Principles.md
- Development-Standards.md
- Coding-Standards.md
- AI-Generation-Rules.md

Server Architecture Documents:

- Server-Solution-Architecture.md
- Api-Architecture.md
- Application-Architecture.md
- Infrastructure-Architecture.md
- POC-Architecture.md

POC Documents:

- POC-Vision.md
- POC-Scope.md
- POC-Mock-Data-Contract.md

POC DRS Documents:

- Upload-API-POC-DRS.md
- Processing-Status-POC-DRS.md
- OCR-Processing-POC-DRS.md
- Extraction-Processing-POC-DRS.md
- Dashboard-API-POC-DRS.md

--------------------------------------------------
OUTPUT MODE
--------------------------------------------------

Generate actual implementation artifacts.

Do NOT generate architecture summaries only.

Generate what would actually be created in the repository.

Return:

- Complete Solution Structure
- Folder Structure
- Project Structure
- Project References
- Base Classes
- DTOs
- Interfaces
- Abstract Services
- Startup Configuration
- Dependency Injection Setup
- Controllers
- Handlers
- Mock Service Implementations
- Build Instructions

--------------------------------------------------
SOLUTION NAME
--------------------------------------------------

Solution:

BoldIdp.Server.sln

--------------------------------------------------
PROJECT STRUCTURE
--------------------------------------------------

src/

├── BoldIdp.Api
│
├── BoldIdp.Application
│
├── BoldIdp.Domain
│
├── BoldIdp.Infrastructure
│
├── BoldIdp.Contracts
│
├── BoldIdp.SharedKernel
│
└── BoldIdp.BackgroundJobs

tests/

├── BoldIdp.UnitTests
│
├── BoldIdp.IntegrationTests
│
└── BoldIdp.ArchitectureTests

--------------------------------------------------
DEPENDENCY RULES
--------------------------------------------------

BoldIdp.Api
    -> Application
    -> Contracts

BoldIdp.Application
    -> Domain
    -> Contracts
    -> SharedKernel

BoldIdp.Infrastructure
    -> Application
    -> Domain
    -> SharedKernel

BoldIdp.BackgroundJobs
    -> Application
    -> Infrastructure

BoldIdp.Domain
    -> NO DEPENDENCIES

BoldIdp.Contracts
    -> NO DEPENDENCIES

BoldIdp.SharedKernel
    -> NO DEPENDENCIES

No project may violate these rules.

--------------------------------------------------
API LAYER
--------------------------------------------------

Generate:

BoldIdp.Api

Include:

- API Versioning
- OpenAPI / Swagger
- Global Exception Middleware
- Correlation ID Middleware
- Request/Response Logging
- Health Checks
- Authentication Placeholder
- Authorization Placeholder
- API Response Wrapper
- Validation Middleware

Base Route:

/api/v1

Generate folders:

Controllers
Middlewares
Extensions
Configuration

--------------------------------------------------
APPLICATION LAYER
--------------------------------------------------

Generate:

- CQRS Infrastructure
- MediatR Setup
- Commands
- Queries
- Handlers
- Validators
- Mapping Profiles
- Pipeline Behaviors

Frameworks:

- MediatR
- FluentValidation

--------------------------------------------------
DOMAIN LAYER
--------------------------------------------------

Generate Base Domain Models

Entities:

DocumentContext

DocumentStatus

OcrResult

ExtractionResult

AuditEntry

TenantContext

UserContext

Interfaces:

IDocumentRepository

IOcrProvider

IExtractionProvider

IStatusProvider

IDashboardProvider

--------------------------------------------------
INFRASTRUCTURE LAYER
--------------------------------------------------

Generate:

Repository Infrastructure

Storage Abstractions

Provider Abstractions

Mock Provider Implementations

Support for future:

- PostgreSQL
- Redis
- Azure Blob Storage
- Azure Document Intelligence
- Syncfusion Smart Extraction
- RabbitMQ
- Azure Service Bus

No implementation yet.

Only abstraction layers.

--------------------------------------------------
CONTRACTS LAYER
--------------------------------------------------

Generate:

Request Models

Response Models

DTOs

Error Contracts

Response Standards

--------------------------------------------------
SHARED KERNEL
--------------------------------------------------

Generate:

Result Pattern

Error Pattern

Error Codes

Pagination Models

Constants

Correlation Context

Base Exceptions

--------------------------------------------------
BACKGROUND JOBS
--------------------------------------------------

Generate:

Background Processing Abstractions

Future:

OCR Queue

Extraction Queue

Workflow Queue

No processing logic yet.

--------------------------------------------------
CONFIGURATION
--------------------------------------------------

Generate:

appsettings.json

appsettings.Development.json

Options Pattern

Strongly Typed Configurations

Feature Flags

--------------------------------------------------
LOGGING
--------------------------------------------------

Framework:

Serilog

Generate:

Structured Logging

Request Logging

Error Logging

Correlation Tracking

--------------------------------------------------
OBSERVABILITY
--------------------------------------------------

Generate:

Health Checks

Liveness Endpoint

Readiness Endpoint

Telemetry Placeholder

Metrics Placeholder

OpenTelemetry Ready Structure

--------------------------------------------------
SECURITY
--------------------------------------------------

Prepare abstractions for:

- JWT Authentication
- OpenID Connect
- SAML
- API Keys

Do not implement flows.

Only abstractions.

--------------------------------------------------
MULTI-TENANCY
--------------------------------------------------

Prepare:

TenantId

TenantResolver

TenantContext

TenantIsolation

Multi-Tenant Pipeline Behaviors

--------------------------------------------------
POC API ENDPOINTS
--------------------------------------------------

Generate mock implementations only.

POST

/api/v1/documents/upload

Response:

{
  "documentId": "DOC001",
  "status": "Uploaded"
}

------------------------------------------

GET

/api/v1/documents/{id}/status

Response:

{
  "documentId": "DOC001",
  "status": "OCRProcessing",
  "progress": 40
}

------------------------------------------

GET

/api/v1/documents/{id}/ocr

Response:

{
  "documentId": "DOC001",
  "confidence": 95,
  "ocrText": "Invoice Number INV001"
}

------------------------------------------

GET

/api/v1/documents/{id}/extraction

Response:

{
  "vendorName": "Northwind",
  "invoiceNumber": "INV001",
  "invoiceDate": "2026-10-14",
  "totalAmount": 4500,
  "confidence": 96
}

------------------------------------------

GET

/api/v1/dashboard

Response:

{
  "uploaded": 5,
  "processing": 2,
  "completed": 3
}

--------------------------------------------------
MOCK PROCESSING STRATEGY
--------------------------------------------------

For POC:

Use in-memory implementations.

Do not use a database.

Use:

ConcurrentDictionary<DocumentId, DocumentContext>

Generate:

Mock OCR Provider

Mock Extraction Provider

Mock Dashboard Provider

--------------------------------------------------
API RESPONSE STANDARD
--------------------------------------------------

Success:

{
  "success": true,
  "data": {}
}

Error:

{
  "success": false,
  "errorCode": "",
  "message": "",
  "correlationId": ""
}

All APIs must follow this contract.

--------------------------------------------------
TESTING
--------------------------------------------------

Framework:

xUnit

Generate:

UnitTests

IntegrationTests

ArchitectureTests

Include:

Dependency Rule Tests

Architecture Rule Tests

API Smoke Tests

--------------------------------------------------
QUALITY REQUIREMENTS
--------------------------------------------------

Generated solution must:

- Compile Successfully
- Follow Clean Architecture
- Follow CQRS
- Follow MediatR Patterns
- Follow FluentValidation Patterns
- Support Multi-Tenancy
- Support Future OCR Providers
- Support Future AI Services
- Support Future Workflow Engine
- Support Production Deployment

--------------------------------------------------
BUILD VALIDATION
--------------------------------------------------

The generated solution must support:

dotnet restore

dotnet build

dotnet test

without modification.

--------------------------------------------------
DELIVERABLES
--------------------------------------------------

Return:

1. Complete Solution Structure
2. Physical Folder Structure
3. Project Responsibilities
4. Dependency Diagram
5. Bootstrapping Flow
6. Generated Base Classes
7. Generated Interfaces
8. Generated Startup Configuration
9. Generated API Skeletons
10. Build Instructions
11. Validation Checklist

The result must serve as the official Bold IDP Server foundation and require minimal architectural rework for future phases.