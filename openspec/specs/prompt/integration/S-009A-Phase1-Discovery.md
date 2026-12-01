# AUTONOMOUS DISCOVERY MODE

Repository:

Bold IDP Server

Specification:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

---

# OBJECTIVE

Perform repository discovery and gap analysis.

Do not modify any source code.

Do not generate migrations.

Do not propose Entity Framework Core, DbContext or migrations; Sprint 1 uses InMemory repositories.

Do not generate schemas.

Do not create implementation files.

This phase is discovery only.

---

# REQUIRED ANALYSIS

Review the entire solution.

Identify:

## Architecture

- Domain Layer
- Application Layer
- Infrastructure Layer
- Persistence Layer
- API Layer
- Background Services

---

## Existing Review Workflow

Locate:

- Review Aggregate
- Approval Handler
- Review Service
- Review Controller
- Status Transition Logic

Document:

```text
InReview
 ↓
Completed
```

flow.

---

## Existing Events

Locate the existing ReviewCompleted event (to be reused; no new ReviewCompletedDomainEvent) and:

- Domain Event Infrastructure
- Event Dispatcher
- Outbox Pattern
- Integration Event Bus

---

## Existing Integration Components

Locate:

- Export Mappings
- Destinations
- Connector Definitions
- Destination Configuration (Sprint 1 is single tenant; do not plan TenantId)

---

## Existing Auditing

Locate:

- Audit History
- Timeline Framework
- Activity Logging
- Event History

---

## Existing Persistence Patterns

Locate:

- Existing repository architecture (interfaces and InMemory implementations)
- Repositories
- Specifications
- Unit Of Work

---

## Existing Background Services

Locate:

- Hosted Services
- Schedulers
- Work Queues

---

# OUTPUT

Create discovery report.

Provide:

## Current Architecture

## Existing Components

## Components Reusable For S-009A

## Components Missing

## Potential Risks

## Files To Create

## Files To Modify

## Persistence Strategy (InMemory repositories; no migrations)

## Recommended Implementation Mapping

---

# ALIGNMENT RULES (S-009A v1.2)

- Reuse the existing ReviewCompleted event. Do NOT create a new ReviewCompletedDomainEvent. Extend the existing review event pipeline.
- Sprint 1 follows the existing repository architecture: implement repository interfaces and InMemory repository implementations.
- Do NOT introduce Entity Framework Core, DbContext, database migrations, a SQL Server provider or a PostgreSQL provider.
- Sprint 1 is single tenant. Do NOT implement TenantId, tenant-aware export isolation or tenant-specific queries.
- Existing MappingDefinition contracts must remain unchanged. No schema package serialization changes. Export Runtime consumes existing MappingDefinition structures.
- Retry semantics: Maximum Attempts = 3 (Attempt 1 = initial execution, Attempts 2 and 3 = retries). Attempt 1 -> Attempt 2 -> Attempt 3 -> FailedPermanent.

---

# EXECUTION RULES

- Do not implement functionality outside the phase scope.
- Build before completion.
- Run tests before completion.
- Fix all build and test failures before reporting completion.

Provide the discovery report (no files created or modified; report Build/Test results of the unmodified baseline and Open Issues).

STOP AFTER REPORT.
