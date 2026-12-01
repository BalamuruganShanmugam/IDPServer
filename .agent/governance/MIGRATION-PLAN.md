# MIGRATION-PLAN

## Purpose

Moves the repository from partial harness guidance to production-ready harness governance.

## Migration steps

1. keep the current product and harness documents as source of truth
2. generate a complete governance registry
3. generate control-plane validators and gates
4. generate runtime manifests and a lock
5. connect evidence collection to task completion
6. add missing API documentation and response standards enforcement
7. add OpenTelemetry and production observability rules
8. add EF Core governance when persistence moves beyond the current in-memory model

## Immediate remediation targets

- XML documentation on public endpoints
- ProducesResponseType and default response metadata on all actions
- explicit ProblemDetails handling
- controller orchestration reduction
- sync-over-async cleanup
- runtime manifest generation
