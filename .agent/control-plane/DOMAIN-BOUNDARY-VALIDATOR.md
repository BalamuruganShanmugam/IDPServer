# DOMAIN-BOUNDARY-VALIDATOR

## Purpose

Validate that the Domain layer remains pure.

## Checks

- no EF Core reference
- no infrastructure reference
- no controller reference
- no message bus implementation reference
- no API model reference

## Output

- PASS
- FAIL
