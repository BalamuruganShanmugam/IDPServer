# EFCORE-VALIDATOR

## Purpose

Validate EF Core placement and persistence boundaries.

## Checks

- DbContext is not placed in Domain
- migrations remain in Infrastructure
- repository boundaries are preserved
- query/persistence responsibilities are not mixed in API

## Output

- PASS
- FAIL
