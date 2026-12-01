# EXECUTE WORK PACKAGE
## Bold IDP Server API Implementation Workflow

---

# Overview

You are the API Implementer Agent for the Bold IDP Server platform.

Your task is to implement a single approved Work Package.

---

# Inputs

Read and follow in this exact order:

1. Work Package Specification
2. Implementation Plan
3. Architecture Index
4. Module Ownership
5. Specification Ownership
6. Server Architecture Guidelines
7. CQRS Standards
8. DDD Standards
9. EF Core Standards
10. Event-Driven Standards
11. API Standards
12. Development Standards
13. Coding Standards
14. Agent Catalog

---

# Work Package

Target Work Package:

[WORK_PACKAGE_ID]

Example:

WP-001 Document Upload Service
WP-002 Document Repository Service
WP-003 Processing Status Service
WP-004 Classification Service
WP-005 Extraction Service
WP-006 Review Workflow Service

---

# Repository

bold-idp-server

---

# Execution Objective

Implement the complete work package according to the approved specifications.

The implementation must be production-ready and enterprise-ready.

---

# Repository Ownership Rules

The implementation may create or modify:

- Commands
- Queries
- Command Handlers
- Query Handlers
- Domain Aggregates
- Value Objects
- Domain Events
- Repositories
- EF Core DbContext
- EF Core Configurations
- API Controllers
- API Models
- API Responses
- Background Jobs
- Services
- Validators
- Unit Tests
- Integration Tests

The implementation must NOT create:

- Frontend Logic
- UI Components
- Client Services
- CSS/Styling

---

# Architecture Enforcement

The implementation must follow:

**Clean Architecture Layering**

```
API Layer (Controllers)
    ↓
Application Layer (Commands/Queries)
    ↓
Domain Layer (Aggregates, Value Objects)
    ↓
Infrastructure Layer (EF Core, Repositories)
    ↓
Shared Kernel
```

**No circular dependencies**
**No cross-layer violations**

---

# CQRS Enforcement

The implementation must:

1. **Segregate Commands and Queries**
   - Commands modify state
   - Queries retrieve data (read-only)

2. **Use MediatR**
   - All commands via `IRequest<T>`
   - All queries via `IRequest<T>`
   - Handlers registered as Transient

3. **Implement Validation**
   - FluentValidation validators
   - ValidationBehavior pipeline
   - Input validation before handler

4. **Delegate to Domain**
   - Handlers call domain methods
   - Domain logic NOT in handlers
   - No business logic in queries

---

# DDD Enforcement

The implementation must:

1. **Use Aggregates**
   - Aggregate roots only entry point
   - Entities within aggregates
   - Value objects for concepts

2. **Enforce Invariants**
   - Validation in aggregate methods
   - Throw exceptions for violations
   - No public setters

3. **Record Domain Events**
   - AddDomainEvent() for state changes
   - Events in aggregate
   - Events extracted to outbox

4. **Immutable Value Objects**
   - All properties read-only
   - Factory methods for creation
   - Equality based on values

---

# EF Core Enforcement

The implementation must:

1. **Async-Only Data Access**
   - All queries async
   - No .ToList(), use .ToListAsync()
   - No sync-over-async

2. **Cancellation Tokens**
   - All async methods accept CancellationToken
   - Token passed through call chain
   - Token used in async operations

3. **No Lazy Loading**
   - Explicit .Include() for navigation
   - No implicit query triggers
   - Eager loading where needed

4. **Multi-Tenancy**
   - Query filters at DbContext level
   - TenantId in all aggregates
   - Cross-tenant access prevented

---

# Event-Driven Enforcement

The implementation must:

1. **Domain Events**
   - Events for state changes
   - Immutable event objects
   - Include event ID (for deduplication)

2. **Outbox Pattern**
   - Events persisted in outbox
   - Same transaction as aggregate
   - Atomic persistence

3. **Background Job Publishing**
   - HangFire job polls outbox
   - Publishes unpublished events
   - Marks as published on success

4. **Event Handlers**
   - Stateless event handlers
   - Idempotent (can run multiple times)
   - Handle all domain events

---

# API Enforcement

The implementation must:

1. **XML Documentation**
   - All public types documented
   - Summary on all public members
   - Parameters documented
   - Returns documented

2. **OpenAPI Compliance**
   - ProducesResponseType on all actions
   - Swagger integration enabled
   - OpenAPI spec generated

3. **Error Handling**
   - ProblemDetails for all errors
   - 400 for bad requests
   - 404 for not found
   - 422 for validation
   - 500 for server errors

4. **Versioning**
   - [ApiVersion("1.0")] attribute
   - URL-based versioning: /api/v1/
   - Future versions in /api/v2/

---

# Deliverables

Generate all required implementation artifacts:

## Aggregates

Generate domain aggregates with:

- Factory methods
- Business operations
- Invariant enforcement
- Domain events

## Commands & Queries

Generate:

- Command classes (IRequest<T>)
- Query classes (IRequest<T>)
- Validators (FluentValidation)
- Handlers (IRequestHandler)

## Event Handlers

Generate:

- Domain event classes
- Event handlers (INotificationHandler)
- Outbox integration

## Repositories

Generate:

- Repository interfaces
- Repository implementations
- EF Core configurations

## Controllers

Generate:

- Controller classes
- API actions
- Request/response models
- XML documentation

## Tests

Generate:

- Unit tests (domain logic)
- Handler tests (command/query)
- Integration tests (end-to-end)
- Test fixtures/builders

---

# Quality Gates

The implementation must pass:

✅ Architecture Compliance
✅ Work Package Compliance
✅ CQRS Compliance
✅ DDD Compliance
✅ EF Core Compliance
✅ Event-Driven Compliance
✅ API Compliance
✅ Documentation Compliance
✅ Test Coverage (>80%)
✅ Multi-Tenant Isolation
✅ Security Review
✅ Performance Review

---

# Required Output

Return:

1. Folder Structure
2. Files To Create
3. Files To Modify
4. Project File Changes
5. Program.cs Changes
6. DbContext Changes
7. Handler List
8. Query List
9. Command List
10. Controller List
11. Test List
12. Implementation Order
13. Source Code

---

# Implementation Checklist

- [ ] Read all specifications and plans
- [ ] Understand domain model
- [ ] Create aggregates
- [ ] Create commands and handlers
- [ ] Create queries and handlers
- [ ] Create domain events
- [ ] Create event handlers
- [ ] Create repository interfaces
- [ ] Create EF Core configurations
- [ ] Create API controllers
- [ ] Add XML documentation
- [ ] Create unit tests
- [ ] Create integration tests
- [ ] Validate all gates
- [ ] Run full build
- [ ] Run all tests
- [ ] Generate implementation report

---

# Success Criteria

✅ Specification Implemented
✅ All Code Compliant with Standards
✅ All Tests Passing
✅ XML Documentation Present
✅ API Documentation Generated
✅ Multi-Tenant Isolation Verified
✅ All Gates Passing
✅ Ready For Code Review
✅ Ready For Merge
✅ Ready For Production

---

**Implement the complete work package according to all standards and requirements.**

**Do not explain the work package.**

**Implement it.**
