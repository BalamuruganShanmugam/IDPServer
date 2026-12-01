# Bold IDP Server Development Standards

## 1. Purpose

Define the development standards for the Bold IDP Server backend platform.

## 2. Delivery Standards

- keep business requirements and implementation separate
- require traceability from BRD to HLR to harness to implementation
- treat API contracts as first-class artifacts
- avoid unapproved scope expansion

## 3. Service Standards

- every service must have a clear owner and boundary
- every external integration must be auditable
- every long-running operation must have retry or compensation strategy
- every security-sensitive action must be logged

## 4. API Standards

- use explicit request and response contracts
- version public APIs
- return actionable validation errors
- preserve idempotency where possible
- avoid breaking changes without a deprecation plan

## 5. Data Standards

- keep tenant-scoped data isolated
- protect sensitive fields
- document retention and archival rules
- never expose direct data store access to consumers

## 6. Security Standards

- enforce authentication and authorization at the boundary
- validate all external inputs
- log security-relevant events
- use encryption in transit and at rest
- treat secrets as managed configuration

## 7. Observability Standards

- structured logging is required
- metrics are required for APIs and background jobs
- traces should be added for cross-service workflows
- correlation identifiers should flow across boundaries

## 8. Testing Standards

- define tests for contract validation, unit behavior, and integration paths
- include negative and permission-denied cases
- include tenant-isolation test coverage
- include recovery and retry coverage for integrations

## 9. AI Integration Standards

- AI or model providers must be wrapped behind controlled contracts
- prompts, retrieval scopes, and outputs must be auditable where applicable
- AI services must not bypass tenant or security rules
- AI outputs must be treated as advisory unless explicitly approved
