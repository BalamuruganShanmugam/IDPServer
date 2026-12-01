# HARNESS-GUIDELINES

## Purpose

Operational guidance for the Bold IDP server harness.

## Required reading order

1. ARCHITECTURE-INDEX.md
2. MODULE-OWNERSHIP.md
3. SPECIFICATION-OWNERSHIP.md
4. IMPLEMENTATION-ROADMAP.md
5. target specification

## Governance rules

- do not implement outside the owning module
- do not widen scope without a parked decision
- do not weaken API, security, or tenancy rules
- do not write evidence-free completion claims
- do not create duplicate specifications

## Evidence rule

A task is not complete until the evidence path exists and matches the current commit state.

## Review rule

Review the diff, not the whole repository, unless the task explicitly changes governance itself.

## Route to human approval

Park decisions that affect:
- security posture
- tenant isolation
- public API contracts
- data retention
- licensing or vendor lock-in
- workflow approval logic
