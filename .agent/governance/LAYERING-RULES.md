# LAYERING-RULES

## Dependency direction

Domain -> Application -> Infrastructure

## Allowed references

- API may reference Application, Contracts, Infrastructure, SharedKernel for composition root purposes.
- Application may reference Domain, Contracts, SharedKernel.
- Infrastructure may reference Application, Domain, SharedKernel.
- BackgroundJobs may reference Application and Infrastructure.

## Disallowed references

- Domain -> Application
- Domain -> Infrastructure
- Contracts -> Infrastructure
- Application -> concrete Infrastructure implementations
- API -> business logic

## Enforcement note

Current architecture tests only verify a small subset of these boundaries. The control plane should expand this into explicit validator coverage.
