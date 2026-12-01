# MODULE-OWNERSHIP

## Purpose

Defines the current module ownership model for Bold IDP server.

## Module ownership

### Domain

Owns:
- entities
- aggregates
- value objects
- domain events
- business rules

### Application

Owns:
- commands
- queries
- handlers
- use-case orchestration
- validators

### Contracts

Owns:
- request models
- response models
- DTOs
- shared enums

### API

Owns:
- endpoints
- controllers
- middleware
- API versioning
- authentication and authorization composition

### Infrastructure

Owns:
- repositories
- storage
- provider integrations
- extraction persistence
- local storage adapters

### BackgroundJobs

Owns:
- hosted background execution
- asynchronous processing workers

### SharedKernel

Owns:
- cross-cutting shared primitives with no domain policy

## Current boundary observations

- Domain is currently isolated from Application references.
- API composes Application and Infrastructure.
- Infrastructure currently contains in-memory persistence and storage adapters.
- Some controller orchestration should move closer to Application or policy boundaries.

## Prohibited ownership

- Domain must not own infrastructure concerns.
- Application must not own concrete persistence implementations.
- API must not own business rules.
- Infrastructure must not define public business policy.
