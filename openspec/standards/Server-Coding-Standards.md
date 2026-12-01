# Bold IDP Server Coding Standards

## 1. Purpose

Define the implementation standards for Bold IDP server code.

## 2. General Rules

- prefer simple, explicit code over clever abstractions
- keep methods small and single-purpose
- use descriptive names for commands, queries, handlers, and services
- avoid hidden side effects
- model intent through types instead of comments where practical

## 3. Layering Rules

- API layer handles transport concerns only
- application layer coordinates use cases and validation
- domain layer contains business concepts and invariants
- infrastructure layer hosts external integrations and persistence details
- shared kernel contains reusable primitives only

## 4. Validation Rules

- validate input at the boundary
- fail fast on malformed requests
- keep validation close to the request model
- never rely on downstream systems for basic correctness checks

## 5. Reliability Rules

- write idempotent handlers when possible
- make failures explicit and traceable
- use cancellation tokens for asynchronous operations
- prefer deterministic mock implementations for POC flows

## 6. Security Rules

- never log secrets, credentials, or tokens
- sanitize untrusted input before use
- keep tenant isolation mandatory
- require authorization checks for protected actions

## 7. Testability Rules

- design for unit testing and architecture testing
- keep infrastructure behind interfaces
- avoid static dependencies that block substitution
- favor deterministic outcomes in tests
