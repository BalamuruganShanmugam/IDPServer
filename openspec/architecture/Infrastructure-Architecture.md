# Bold IDP Server Infrastructure Architecture

## 1. Purpose

Define the infrastructure architecture for the Bold IDP Server foundation scaffold and the future persistence and storage model.

## 2. Infrastructure Goals

- keep persistence replaceable
- keep document storage replaceable
- keep logging and external integrations isolated
- prepare for future PostgreSQL and Azure Blob Storage adoption
- preserve testability of the application layer

## 3. Infrastructure Responsibilities

### 3.1 Persistence

The infrastructure layer will later provide relational persistence through PostgreSQL.

For the POC, persistence should remain optional or mocked according to the scope.

### 3.2 Object Storage

The infrastructure layer will later provide object storage through Azure Blob Storage.

For the POC, file persistence should not be treated as production storage.

### 3.3 Logging

Serilog should be configured through infrastructure composition so the application and API layers remain clean.

### 3.4 Health and Diagnostics

The infrastructure layer should support future health checks, diagnostics, and operational telemetry.

### 3.5 External Integration

Future integration adapters should be isolated so the platform can add enterprise systems without changing core business logic.

## 4. Future PostgreSQL Direction

PostgreSQL is the intended relational store for future stateful implementation.

Design requirements:

- support document metadata persistence
- support document status, current stage, and progress persistence
- support audit and reporting datasets later
- support tenant-scoped storage patterns
- support migrations and schema evolution

## 5. Future Azure Blob Storage Direction

Azure Blob Storage is the intended document and artifact store for future stateful implementation.

Design requirements:

- store original files and derived artifacts separately from relational data
- support tenant-aware container or prefix strategy
- support secure access patterns
- support lifecycle and retention planning

## 6. Composition Root Direction

The API host should assemble application services and infrastructure services through a single composition root.

The composition root should configure:

- dependency injection
- logging
- validation
- OpenAPI / Swagger
- health checks when enabled
- future persistence and storage services

## 7. Replaceability Rules

Infrastructure choices must not leak into domain or application code.

The following concerns should be abstracted:

- repository access
- blob/file storage access
- time and clock access where useful
- external service clients
- message or background job adapters when introduced

## 8. POC Infrastructure Scope

For the initial POC, infrastructure may remain minimal and in-memory, provided the architecture leaves a clean path to PostgreSQL and Azure Blob Storage.

## 9. Success Criteria

- the infrastructure layer can be swapped without rewriting core use cases
- future persistence and storage are acknowledged in the architecture from day one
- the POC remains lightweight and focused on validating contracts rather than storage design
