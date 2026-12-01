# WP-012 Integration Framework

## 1. Purpose

Establish the connector framework that every source and destination adapter in WP-013 builds on: the domain model, the connector contracts, the typed job envelope, the credential store, the outbound HTTP factory, the permission set and the Integrations administration API surface.

This work package contains **no vendor-specific adapter**. It is the platform capability that makes adding the eleventh source a configuration change rather than a new feature.

## 2. Requirements

Implements:

- `docs/requirements/Integrations-Requirements.md` — Sections 7, 8 and 10
- `openspec/specs/integrations/spec.md` — Framework, Configuration/credentials/tenancy, Reliability sections

Depends on:

- `docs/harness/Phase-1-Core-IDP-Harness.md` §5.9 Enterprise Integration, §6.1 Ingestion Architecture, §6.5 Integration Architecture
- `docs/architecture/foundation-architecture.md` (shared lifecycle model)
- `openspec/specs/default-tenant/spec.md` (tenant resolution)

## 3. Scope

### In Scope

- Domain: `IntegrationConnection`, `IntegrationDelivery`, `IntegrationSyncRun`, `ApiClient`, `EnvironmentVariable`
- Application: `ISourceConnector`, `IDestinationConnector`, `IIntegrationJobQueue`, `IntegrationHealthService`, `IntegrationMappingService`, connector permission set
- Infrastructure: `SecretStore`, `OutboundHttpClientFactory`, in-memory and durable job-queue adapters
- Api: `IntegrationsController`, `IntegrationApiClientsController`, `IntegrationEnvironmentVariablesController`, `IntegrationUploadLinksController`
- Generalisation of `IDocumentStorageService` to accept a stream-based save
- Additive source metadata on `DocumentContext` and `BoldIdp.Domain.Documents.Document`
- OpenAPI coverage for every new route

### Out of Scope

- Any vendor connector implementation (WP-013)
- The React Integrations UI (WP-014)
- Real queue infrastructure beyond the adapter seam
- Tenant administration (SDK-015)

## 4. API Contract

| Method | Route | Permission | Purpose |
|---|---|---|---|
| `GET` | `/api/v1/integrations/sources` | `Integration.Read` | List configured sources |
| `GET` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Read` | Get one source |
| `GET` | `/api/v1/integrations/sources/catalog` | `Integration.Read` | Supported source types + configuration schemas |
| `POST` | `/api/v1/integrations/sources` | `Integration.Manage` | Create a source (`Disabled`) |
| `PUT` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Manage` | Update a source |
| `DELETE` | `/api/v1/integrations/sources/{sourceId}` | `Integration.Manage` | Delete a source |
| `POST` | `/api/v1/integrations/sources/{sourceId}/test` | `Integration.Test` | Connectivity test |
| `POST` | `/api/v1/integrations/sources/{sourceId}/enable` | `Integration.Manage` | Enable (requires a prior successful test) |
| `POST` | `/api/v1/integrations/sources/{sourceId}/disable` | `Integration.Manage` | Disable |
| `POST` | `/api/v1/integrations/sources/{sourceId}/sync` | `Integration.Manage` | Trigger a pull (`202` + job id) |
| `GET` | `/api/v1/integrations/sources/{sourceId}/sync-runs` | `Integration.Read` | Sync history |
| `GET` | `/api/v1/integrations/sources/{sourceId}/health` | `Integration.Read` | Health record |
| `GET` | `/api/v1/integrations/destinations` | `Integration.Read` | List configured destinations |
| `GET` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Read` | Get one destination |
| `GET` | `/api/v1/integrations/destinations/catalog` | `Integration.Read` | Supported destination types + schemas |
| `POST` | `/api/v1/integrations/destinations` | `Integration.Manage` | Create a destination (`Disabled`) |
| `PUT` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Manage` | Update a destination |
| `DELETE` | `/api/v1/integrations/destinations/{destinationId}` | `Integration.Manage` | Delete a destination |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/test` | `Integration.Test` | Connectivity test |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/enable` | `Integration.Manage` | Enable |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/disable` | `Integration.Manage` | Disable |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/deliver` | `Integration.Manage` | Force delivery for a document |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/deliveries` | `Integration.Read` | Delivery attempts |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/deliveries/{deliveryId}` | `Integration.Read` | One delivery attempt (redacted) |
| `POST` | `/api/v1/integrations/destinations/{destinationId}/deliveries/{deliveryId}/retry` | `Integration.Manage` | Manual retry |
| `GET` | `/api/v1/integrations/destinations/{destinationId}/health` | `Integration.Read` | Health record |
| `GET` | `/api/v1/integrations/api-clients` | `Integration.Read` | List API clients |
| `POST` | `/api/v1/integrations/api-clients` | `Integration.Manage` | Create a client (secret returned once) |
| `PUT` | `/api/v1/integrations/api-clients/{clientId}` | `Integration.Manage` | Update a client |
| `DELETE` | `/api/v1/integrations/api-clients/{clientId}` | `Integration.Manage` | Revoke a client |
| `POST` | `/api/v1/integrations/api-clients/{clientId}/rotate-secret` | `Integration.Manage` | Rotate the secret (returned once) |
| `POST` | `/api/v1/integrations/api-clients/{clientId}/test` | `Integration.Test` | Validate that the client can obtain a token |
| `GET` | `/api/v1/integrations/environment-variables` | `Integration.Read` | List variables (masked) |
| `GET` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Read` | Get one variable's metadata and masked fingerprint |
| `POST` | `/api/v1/integrations/environment-variables` | `Integration.Secret` | Create a variable |
| `PUT` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Secret` | Rotate a variable |
| `DELETE` | `/api/v1/integrations/environment-variables/{name}` | `Integration.Secret` | Delete (blocked while referenced) |
| `POST` | `/api/v1/integrations/upload-links` | `Integration.Manage` | Issue a mobile upload link |
| `GET` | `/api/v1/integrations/upload-links` | `Integration.Read` | List issued links |
| `DELETE` | `/api/v1/integrations/upload-links/{linkId}` | `Integration.Manage` | Revoke a link |
| `POST` | `/api/v1/integrations/upload-links/{linkId}/upload` | *(token-scoped)* | Public mobile upload route |
| `GET` | `/api/v1/integrations/upload-links/{linkId}/upload` | *(token-scoped)* | Public link status and remaining allowance |

All responses use the `ApiResponse<T>` envelope. All routes carry `[ApiVersion("1.0")]` and the template `api/v{version:apiVersion}/integrations`.

## 5. Acceptance Criteria

- [ ] `ISourceConnector` and `IDestinationConnector` are defined in `BoldIdp.Application` with no vendor types in their signatures
- [ ] `BoldIdp.Domain` contains no reference to assemblies beginning with `Syncfusion`, `Azure`, `Abbyy`, `Google`, `Amazon`, `BoldIdp.Infrastructure` or `BoldIdp.Application` (architecture test green), and the test's banned list is extended with `AWSSDK` so the AWS SDK cannot enter the Domain undetected
- [ ] The typed job envelope carries job type, tenant ID, payload and attempt count
- [ ] A connector cannot be enabled without a recorded successful connectivity test
- [ ] Every read API returns secrets as a masked fingerprint only
- [ ] A connector can reference a secret by environment-variable name; the connector record holds no secret value
- [ ] A dedicated `IntegrationPermissions` class with its own claim type registers `Integration.Read`, `Integration.Manage`, `Integration.Test` and `Integration.Secret`, with one ASP.NET policy per permission
- [ ] `PlaceholderAuthenticationHandler` resolves the integration permission claim and does not grant integration permissions by default
- [ ] Every route rejects a caller lacking the required permission (403) and an unauthenticated caller (401)
- [ ] Every connector query filters by tenant before applying predicates
- [ ] A failed delivery retries with exponential backoff, then enters a dead-letter state that can be replayed
- [ ] `IDocumentStorageService` accepts a stream-based save; the existing `IFormFile` overload still compiles and passes its tests
- [ ] `BoldIdp.Domain.Documents.Document` (the live repository entity) carries `SourceKind`, `SourceConnectorId`, `SourceExternalId`, `SourceLocation`, `SourceRetrievedAtUtc`; the legacy `DocumentContext` mirrors them
- [ ] Existing upload, repository, status, review and schema routes are unchanged; the existing test suite stays green
- [ ] OpenAPI generation includes every new route and every new response model
- [ ] Every route listed in §4 of this work package exists, including `GET /api/v1/integrations/environment-variables/{name}`, `GET /api/v1/integrations/upload-links/{linkId}/upload` and `POST /api/v1/integrations/api-clients/{clientId}/test`

## 6. Testing Plan

| Suite | Coverage |
|---|---|
| Unit — `tests/BoldIdp.UnitTests/Integrations/` | Connector contract behaviour, configuration schema validation, secret masking, mapping projection, retry/backoff policy, health transitions |
| Unit — `tests/BoldIdp.UnitTests/Integrations/Queue/` | Typed envelope routing, FIFO, cancellation, attempt increment |
| Integration — `tests/BoldIdp.IntegrationTests/Integrations/` | Every route's auth matrix, tenant isolation, envelope shape, enable-after-test rule, secret write-only behaviour |
| Architecture — `tests/BoldIdp.ArchitectureTests/` | Domain vendor ban, layering, single-registration rule for the connector catalog |

Naming follows the dominant convention in the existing suites, for example `MethodUnderTest_Condition_ExpectedOutcome` (as in `Approve_Blocks_On_Required_Field_Absent_From_Review_Per_Schema_Recheck`) or `MethodUnderTest_Should_ExpectedOutcome`. The architecture-test convention is `Subject_Assembly_Should_Not_Depend_On_X`.

## 7. Dependencies

| Dependency | Reason |
|---|---|
| `IBackgroundJobQueue` typed-envelope change | Connector jobs cannot be routed without a type |
| `IDocumentStorageService` stream overload | Non-HTTP sources have no `IFormFile` |
| `ReviewPermissions` extension | Route-level authorization for integrations |
| `DefaultTenantProvider` | Tenant scoping until SDK-015 lands |

## 8. Risks

| ID | Risk | Mitigation |
|---|---|---|
| WP12-R1 | No durable persistence for connection and delivery state | Land the repository seam with an in-memory adapter now; the durable adapter is a separate task |
| WP12-R2 | Broadening `IDocumentStorageService` breaks existing callers | Add an overload rather than changing the existing signature |
| WP12-R3 | Permission model diverges from `ReviewPermissions` / `SchemaPermissions` | Model the new constants on the existing shape and register them in the same way |

## 9. Log

| Date | Change | Author |
|---|---|---|
| 2026-11-05 | Initial work package authored from REQ-INTEGRATIONS-001 | Bold Create Agent |
