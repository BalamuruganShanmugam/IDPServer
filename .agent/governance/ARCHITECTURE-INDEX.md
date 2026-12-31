# ARCHITECTURE-INDEX

## Purpose

Central navigation map for Bold IDP server governance.

## Repository map

- src/BoldIdp.Api — start-up program only
- src/BoldIdp.Server — endpoints, middleware, composition root
- src/BoldIdp.Application — CQRS use cases, validators, orchestration
- src/BoldIdp.Domain — entities, value objects, business rules
- src/BoldIdp.Infrastructure — persistence, storage, extraction providers, repositories
- src/BoldIdp.Contracts — DTOs, request/response contracts
- src/BoldIdp.SharedKernel — shared cross-cutting primitives
- src/BoldIdp.BackgroundJobs — background execution host
- tests/BoldIdp.UnitTests — unit coverage
- tests/BoldIdp.IntegrationTests — integration coverage
- tests/BoldIdp.ArchitectureTests — layering and dependency checks

## Document sources

- docs/brd/Business-Requirements.md
- docs/hlr/Phase0-Platform-Foundation-HLR.md
- docs/hlr/Phase1-Core-IDP-HLR.md
- docs/harness/Product-Vision-Harness.md
- docs/harness/Phase-0-Platform-Foundation-Harness.md
- docs/harness/Phase-1-Core-IDP-Harness.md
- openspec/architecture/*.md
- openspec/phase0/Phase-0-Platform-Foundation.md
- openspec/phase1/Phase-1-Core-IDP.md

## Current architecture posture

- Clean Architecture is directionally present.
- CQRS is present in Application through MediatR.
- API versioning and Swagger are present in the API layer.
- Runtime governance is not yet present.
- EF Core is not yet part of the solution.
- OpenTelemetry is not yet configured.

## Navigation rule

Before making changes, resolve:

1. module owner
2. specification owner
3. phase scope
4. dependency direction
5. runtime gate impact

## Reference comparison

The reference harness includes a stronger execution loop, explicit control-plane ownership, evidence tracking, and a lock. Bold IDP currently has architecture direction, but not the governance machinery.
