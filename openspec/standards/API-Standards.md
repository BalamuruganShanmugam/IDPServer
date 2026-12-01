# Bold IDP Server API Standards

## 1. Purpose

Define the server API contract rules for Bold IDP.

## 2. Contract Rules

- use versioned routes under /api/v1 unless a new version is explicitly approved
- keep request and response models explicit and stable
- standardize response envelopes for POC and platform APIs
- document success and failure shapes consistently
- prefer idempotent operations where practical

## 3. Routing Rules

- controllers must align with resource boundaries
- use nouns for resources and verbs only when the action is a workflow boundary
- separate health endpoints from business endpoints
- keep route parameters strongly typed and validated

## 4. Error Handling Rules

- return clear, deterministic error messages
- do not expose stack traces or internal secrets
- include correlation identifiers in error responses where available
- map validation failures to predictable client-safe responses

## 5. Security Rules

- protect all non-health endpoints by default
- design for JWT, OpenID Connect, SAML, and API key support through abstractions
- never weaken authentication or authorization without approved review
- preserve tenant context across the request pipeline

## 6. Observability Rules

- include correlation IDs in responses and logs
- expose readiness and liveness endpoints
- log request metadata without sensitive payloads
- keep metrics and telemetry integration points explicit
