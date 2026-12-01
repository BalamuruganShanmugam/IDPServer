# SPECIFICATION-OWNERSHIP-REFERENCE

## Purpose

Reference pattern for mapping canonical specifications to repository ownership.

## Required fields

- specification name
- owning module
- owning phase
- owning decision record
- duplicate detection notes

## Minimum rule set

- one feature family must have one canonical owner
- any overlap must be resolved before implementation
- implementation notes must not become a second specification
- governance files must remain the source of truth for ownership and routing

## Recommended structure

| Specification | Owning module | Notes |
| --- | --- | --- |
| business requirements | governance | product source of truth |
| harness guidance | governance | control-plane source of truth |
| solution architecture | architecture governance | layer and boundary source of truth |
| feature specification | application or API | execution source of truth |

