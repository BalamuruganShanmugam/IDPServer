# Bold IDP Server Coding Standards

This file is retained as the core server coding standard index.

For server-specific implementation rules, use openspec/standards/Server-Coding-Standards.md.

## 1. Purpose

Define coding expectations for backend implementation work.

## 2. Core Rules

- keep code modular and readable
- prefer small functions with clear responsibilities
- handle errors explicitly
- avoid hidden side effects
- use typed contracts where the language supports them
- use descriptive names for services, commands, and events

## 3. Backend Practices

- validate inputs at the boundary
- treat tenant context as mandatory
- avoid direct coupling between unrelated services
- keep business rules isolated from transport concerns
- prefer async processing for long-running work

## 4. Reliability Practices

- build idempotent handlers where possible
- support retries for transient failures
- use timeouts for external dependencies
- make failure states visible and traceable

## 5. Security Practices

- never log secrets or credentials
- sanitize all untrusted input
- authorize every protected action
- apply least privilege for service accounts
