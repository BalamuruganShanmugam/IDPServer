# ARCHITECTURE-BOUNDARIES

## Clean Architecture rules

### Domain

May not reference:
- infrastructure
- EF Core
- controllers
- messaging implementations
- API models

### Application

May reference:
- Domain

May not reference:
- concrete infrastructure implementations

### Contracts

May not reference:
- infrastructure

### API

May not contain:
- business logic
- domain logic
- persistence logic

### Infrastructure

Owns concrete technical implementations only.

## Current observation

The current solution is close to this model, but controller orchestration and sync-over-async construction paths should be removed before a production harness is claimed.
