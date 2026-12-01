# CQRS-VALIDATOR

## Purpose

Verify request/response separation.

## Checks

- commands and queries are distinct
- handlers exist for each request
- controllers delegate work to MediatR or equivalent orchestration
- business logic is not embedded in controllers

## Output

- PASS
- FAIL
