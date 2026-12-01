# LAYERING-VALIDATOR

## Purpose

Check that dependencies flow in the approved direction.

## Checks

- Domain is the innermost layer
- Application depends on Domain only
- Infrastructure depends outward, not inward
- API remains a composition root

## Output

- PASS
- FAIL
