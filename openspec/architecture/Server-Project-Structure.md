# Bold IDP Server Project Structure

## 1. Purpose

Define the production-ready repository layout for the Bold IDP server.

## 2. Solution Layout

```text
BoldIdp.Server.sln
src/
├── BoldIdp.Api
├── BoldIdp.Application
├── BoldIdp.Domain
├── BoldIdp.Infrastructure
├── BoldIdp.Contracts
├── BoldIdp.SharedKernel
└── BoldIdp.BackgroundJobs
tests/
├── BoldIdp.UnitTests
├── BoldIdp.IntegrationTests
└── BoldIdp.ArchitectureTests
```

## 3. Layer Responsibilities

### BoldIdp.Api

- HTTP endpoints
- middleware pipeline
- Swagger and health checks
- authentication and authorization composition

### BoldIdp.Application

- CQRS commands and queries
- handlers and validators
- orchestration and pipeline behaviors
- mapping and use case coordination

### BoldIdp.Domain

- core entities and value objects
- domain services and interfaces
- business invariants and model rules

### BoldIdp.Infrastructure

- repositories
- queue abstractions
- storage and connector implementations
- future persistence and external integrations

### BoldIdp.Contracts

- request and response models
- API DTOs
- response envelope models

### BoldIdp.SharedKernel

- result and error primitives
- paging and correlation helpers
- common exceptions and constants

### BoldIdp.BackgroundJobs

- queue-based background work abstractions
- future OCR and extraction processing hooks

## 4. Dependency Rules

- Api depends on Application, Contracts, Infrastructure, SharedKernel
- Application depends on Domain, Contracts, SharedKernel
- Infrastructure depends on Application, Domain, SharedKernel
- BackgroundJobs depends on Application and Infrastructure
- Domain depends on no other project
- Contracts depends on no other project
- SharedKernel depends on no other project

## 5. Test Layout

- Unit tests validate isolated behavior
- Integration tests validate host-level wiring and HTTP behavior
- Architecture tests validate dependency boundaries
