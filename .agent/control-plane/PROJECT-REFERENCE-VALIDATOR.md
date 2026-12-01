# PROJECT-REFERENCE-VALIDATOR

## Purpose

Validate project reference direction and composition root boundaries.

## Checks

- solution references follow layer direction
- API references application and infrastructure only for composition
- domain has no upward references
- test projects do not introduce production-layer leakage

## Output

- PASS
- FAIL
