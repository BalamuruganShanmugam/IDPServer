# DOTNET10-ARCHITECTURE-REFERENCE.md
## Bold IDP Enterprise .NET 10 Architecture Reference

---

# Purpose

Canonical architecture reference for:

```text
.NET 10

ASP.NET Core Web API

Clean Architecture

CQRS

Event Driven Processing

Enterprise IDP Backend
```

---

# Architecture Style

Required:

```text
Clean Architecture

CQRS

Vertical Slice

Dependency Injection

Domain Driven Design

Background Processing

Cloud Native Design
```

---

# Solution Structure

```text
src/

    BoldIdp.Api

    BoldIdp.Application

    BoldIdp.Domain

    BoldIdp.Infrastructure

    BoldIdp.Contracts

    BoldIdp.Jobs

    BoldIdp.Observability
```

---

# Domain Layer Rules

Owns:

```text
Entities

Aggregates

Value Objects

Domain Events

Business Rules
```

Must NOT reference:

```text
Infrastructure

EF Core

Controllers

External Services

Storage

Messaging
```

---

# Application Layer Rules

Owns:

```text
Commands

Queries

Handlers

Use Cases

Workflow Orchestration
```

May reference:

```text
Domain
```

Must NOT reference:

```text
Infrastructure Implementations
```

---

# Infrastructure Layer Rules

Owns:

```text
Persistence

Repositories

Storage

Messaging

External Providers
```

---

# Contracts Layer Rules

Owns:

```text
DTOs

Requests

Responses

Contracts

Enums
```

Must NOT reference:

```text
Infrastructure
```

---

# API Layer Rules

Owns:

```text
Endpoints

Controllers

Authentication

Authorization

Middleware
```

Must NOT contain:

```text
Business Logic

Workflow Logic

Validation Logic
```

---

# CQRS Requirements

Every operation must be:

```text
Command

or

Query
```

Examples:

```text
CreateDocumentCommand

ApproveReviewCommand

GetDocumentQuery
```

---

# Async Rules

Required:

```text
async/await

CancellationToken

Task<T>
```

Forbidden:

```text
.Wait()

.Result

Thread.Sleep()
```

---

# Dependency Injection

Required:

```text
Constructor Injection

Service Registration

Options Pattern
```

Forbidden:

```text
Service Locator
```

---

# Observability

Required:

```text
OpenTelemetry

Structured Logging

Health Checks

Metrics

Tracing
```

---

# Success Criteria

✅ Clean Architecture

✅ CQRS

✅ Layer Isolation

✅ Async First

✅ Cloud Ready

✅ Enterprise Maintainability