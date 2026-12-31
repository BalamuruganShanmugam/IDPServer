# Server Foundation

Spec format: leaf-v3
Specification ID: SV-FOUNDATION
Domain: platform
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

What every server module depends on: start-up, authentication schemes, error bodies, tenants, persistence, queues, storage, background services and configuration. Module behaviour is in the other leaves.

## 1. Projects

| Project | Holds |
|---|---|
| `BoldIdp.Api` | controllers, authentication handlers, middleware, `Program.cs` |
| `BoldIdp.Application` | MediatR commands and queries, pipeline, reviews, schemas, exports, intake, identity, AI |
| `BoldIdp.Domain` | aggregates, value objects, rules without I/O |
| `BoldIdp.Infrastructure` | EF Core, storage, OCR and extraction, dispatchers, mail, SFTP, AI client |
| `BoldIdp.Contracts`, `BoldIdp.SharedKernel` | document DTOs; correlation id, results, constants |
| `BoldIdp.BackgroundJobs` | registration stub; the real workers are hosted services in Application |

Some interfaces exist twice under the same name: `BoldIdp.Domain.IDocumentRepository` (the full `DocumentContext`) and `BoldIdp.Application.Abstractions.Repositories.IDocumentRepository` (the small `Document` record used by the job runner). Older storage and queue code uses the namespace `Bold.IDP`. Check the namespace before injecting.

## 2. Requests

Order: forwarded headers, correlation id, review metrics, request log, response header, global exceptions, review problem details, monitoring problem details, routing, CORS, rate limiter, authentication, authorization, controllers. `ValidationMiddleware` is empty.

- Every endpoint needs a signed-in caller unless it has `[AllowAnonymous]` (fallback policy). `/health/*` and `/` are open. Swagger is on in every environment.
- Authentication: a `Bearer` token uses `SessionAuthenticationHandler`. Without one, `PlaceholderAuthenticationHandler` answers only in the Development environment and only when `Identity:AllowPlaceholderAuthentication` is true. It signs any caller in as a tenant administrator, adjustable with `X-User-Id`, `X-User-Name`, `X-User-Role` and `X-User-Permissions`. It is ignored outside Development, so it cannot be enabled in production.
- Permissions are claims from `RolePermissionMap`; schema limits are `schema_scope` claims (S-MR).
- MediatR behaviours, in order: `ValidationBehavior` (FluentValidation), `ReviewScopeBehavior`, `DocumentScopeBehavior`.
- `X-Correlation-Id` is read or created, returned, and stored on audit entries.

## 3. Error bodies

| Area | Shape |
|---|---|
| `/api/v1/reviews*` | `application/problem+json` for every failure, also 401, 403 and 404 (`ReviewProblemMapper`) |
| `/api/v1/monitor*`, `/api/v1/analytics*` | problem+json for 401, 403, 422 |
| Schema packages, sources, users, AI | `ProblemDetails` built in the controller |
| Documents, destinations, environment variables | `{ "error": "..." }` or plain text |
| Any other failure | `GlobalExceptionMiddleware`: `ApiResponse` with 409 for `DocumentLifecycleException`, 404 for `OutOfScopeException`, otherwise 500 with a reference (the exception text only in Development and Testing) |

Trap: outside `/reviews`, a FluentValidation failure is not mapped and becomes a 500 (SG-04). Validate in the controller or map it before relying on a validator.

## 4. Tenants

Single tenant (ST-001). Two ids are in use and they are different:

| Id | Used for |
|---|---|
| `DefaultTenant.Id` = `11111111-...` | documents, reviews, users, email, folder, SFTP and REST API sources, AI settings |
| `00000000-0000-0000-0000-000000000001` | destinations, environment variables, `/integrations/sources`, export jobs |

Code that crosses the two must choose the right one. Places that do not are SG-02 and SG-03.

`X-Tenant-Id` is ignored everywhere except in `IntegrationDestinationsController.ResolveTenantId` and `EnvironmentVariablesController`, which trust it (SG-11).

## 5. Persistence

- `Database:Provider`: `InMemory` (default, everything is lost on restart), `PostgreSql`, `SqlServer`. Registration: the in-memory set first, then database replacements in `Infrastructure.cs`.
- Migrations per engine under `Persistence/Migrations`: InitialCreate, AddEnvironmentVariablesAndSftp, AddIdentityTables, AddReviewLockSessions. Applied at start-up unless `Database:ApplyMigrationsOnStartup` is false; then a missing migration stops start-up.
- Rules for columns, JSON and stored names: ST-002.
- Generic table `bold_entities`: AI settings and usage, package version copies and review pins.
- Not in the database, whatever the provider: email, folder and SFTP sources, mailbox sign-ins and import ledgers (file or memory, section 8), source activity, OAuth state, connector credentials.

## 6. Background services

| Service | Interval | Purpose |
|---|---|---|
| `BackgroundDocumentProcessor` | queue | document processing, `Processing:Workers` (0 = half the CPUs, 1 to 4; at most 16) |
| `RematchWorker` | queue | schema re-match, `Processing:SchemaRematch:Workers` (4) |
| `ReviewLockExpiryService` | 30 s | releases expired locks |
| `ReviewEventConsumerHostedService`, `ReviewFailedEventRetryHostedService` | stream, 30 s | review outcomes |
| `ExportSchedulerHostedService` | 30 s | exports |
| Email, folder and SFTP schedulers | 30 s tick | source polling |
| `ReviewBackfillHostedService` | once at start | creates missing reviews, repairs tenants and statuses, fills history |
| `MetadataBackfillHostedService` | once at start | only with `Processing:MetadataBackfill:Enabled` |
| `IdentityBootstrapHostedService` | once at start | first administrator |

With a database the job table is the queue: a job is claimed with a 10 minute lease that every stage update renews. In memory it is a channel, and unfinished jobs are queued again when the worker starts.

## 7. Files

`IObjectStore`: Local, S3, AzureBlob, GoogleCloudStorage (`Storage:Provider`). Keys look like `2026/11/{guid}.pdf`. `Storage:VerifyOnStartup` writes, reads and deletes a probe file. Bytes are not kept on the document.

## 8. Configuration that must be set outside development

| Setting | If missing |
|---|---|
| `Database:Provider`, `Database:ConnectionString` | data lives in memory |
| `Audit:Integrity:Keys` and `ActiveKeyId` (base64, 32 bytes or more), optional | when neither is set, the key is derived from `Integrations:SecretEncryptionKey` (HKDF-SHA256, id `derived-<fingerprint>`); start-up fails when that is not base64 of 32 bytes or more, or when only one of the two is set |
| `Integrations:SecretEncryptionKey` | start-up fails. Covers Environment Variables and the AI key only; intake secrets use the Data Protection key ring below |
| `Identity:BootstrapAdmin` | nobody can sign in to an empty database |
| `App:PublicUrl` (full http or https address) | start-up logs a warning; links point to `http://localhost:5173` and Microsoft or Google mailbox sign-in is refused. Also the return address of the mailbox sign-in, an allowed origin and the address shown for API sources. Never taken from the request |
| `Email:Host`, `Email:Username` (an email address, also the sender) | no mail is sent; an administrator copies the link (logged only in Development) |
| `EmailIntake:ConnectorMode` (development only) | `Live`; `appsettings.Development.json` sets `Fake` (simulated mailboxes), which every other environment ignores |
| `ApiIntake:DataProtectionKeysPath` | encrypted intake secrets may be unreadable after a redeploy |
| `Cors:AllowedOrigins` | only for client origins other than `App:PublicUrl`; wildcards stop start-up |
| `Syncfusion:LicenseKey` | reported by readiness |

Limits: sign-in endpoints 20 calls per minute per address (`Security:AuthRequestsPerMinute`); `X-Forwarded-For` is trusted only from private networks and `Security:TrustedProxyNetworks`.

Health: `/health/live`, `/health/ready` (text), `/health/details` (JSON per check). The placeholder review services keep readiness informed: thresholds, required-field schema and reviewer lookup are still defaults.

## 9. Constraints

- `DocumentContext.Status` changes only through `TransitionTo`; an architecture test forbids other writers.
- Domain must not reference Infrastructure, Application or vendor packages (`tests/BoldIdp.ArchitectureTests`).
- Several instances on one database are supported for documents, reviews, jobs and exports. Source polling is not: its locks and stores are per instance.

## Acceptance Criteria

- AC-1 An endpoint without `[AllowAnonymous]` answers 401 without a session.
- AC-2 Outside development no exception text reaches the caller.
- AC-3 Start-up fails when no audit key is configured and none can be derived from `Integrations:SecretEncryptionKey`, unless `AllowEphemeralKey` is true; that setting is honoured only in the Development environment.

Tests: `tests/BoldIdp.IntegrationTests/` (`ApiSmokeTests`, `CorsTests`, `Phase4HealthApiTests`), `tests/BoldIdp.ArchitectureTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-24 | not assigned | not assigned | feature | Audit key derived from `Integrations:SecretEncryptionKey` when no audit key is configured; configured keys unchanged. `AuditIntegrityDerivedKeyTests`, `EncryptionKeyStartupTests` | 8, AC-3 |
| 2026-12-24 | not assigned | not assigned | feature | Removed the settings nothing read: `Queue:*`, `Storage:UseBlobStorage`, `Storage:BlobContainerName`. Deployment guides corrected (key ring, client secrets, source storage, web app licence) | 8 |
| 2026-12-24 | not assigned | not assigned | feature | One public address, `App:PublicUrl`, replaces `Identity:InvitationBaseUrl` and is the default for the mailbox redirect address and an allowed origin. `PublicUrlTests` | 8 |
| 2026-12-24 | not assigned | not assigned | feature | Removed duplicate settings: `Database:UsePostgreSql` (use `Database:Provider`) and `ApiIntake:PublicBaseUrl` (API source addresses use `App:PublicUrl`). `publicBaseUrl` in the API is unchanged | 8 |
| 2026-12-24 | not assigned | not assigned | feature | Email, folder and SFTP sources, mailbox sign-ins and import ledgers are stored in the database (no migration); file storage and `EmailIntake:Storage:*` removed; one poll per source across instances (closes SG-05). Tests NOT RUN | 8 |
| 2026-12-24 | not assigned | not assigned | feature | `EmailIntake:OAuth:RedirectBaseUrl` removed: the mailbox sign-in always returns to `App:PublicUrl`. `PublicUrlTests`, `EmailIntakeOAuthTests`. Full test run NOT RUN | 8 |
| 2026-12-24 | not assigned | not assigned | feature | Real mailboxes (`Live`) are the default; `Fake` is honoured only in development. `MailboxModeTests` NOT RUN | 8 |
| 2026-12-24 | not assigned | not assigned | feature | `Email:FromAddress`, `Email:FromName` and `Email:EnableSsl` removed: emails are sent from `Email:Username` as "Bold IDP", always with TLS. `SmtpInvitationEmailSenderTests`. Full test run NOT RUN | 8 |
