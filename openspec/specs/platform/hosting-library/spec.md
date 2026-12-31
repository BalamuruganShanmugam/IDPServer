# Bold IDP Hosting Library

Spec format: leaf-v3
Specification ID: SV-HOSTING
Domain: platform
Repository: server
Status: APPROVED (built, except the replacement of MediatR; tested on Windows; guide, sample app and package made, version `0.2.0-preview`; not released: Linux, the Docker image, D6, D8 and the package feed are open)
Work item: TBD

## Purpose

Let a .NET 10 application use every Bold IDP feature through C# methods from one package, `BoldIdp.Hosting`, while the Docker server keeps working unchanged. Requirements: [REQ-HOSTING-001](../../../../docs/requirements/Hosting-Library-Requirements.md).

## Background

- The business code already sits in `BoldIdp.Application`, `BoldIdp.Domain`, `BoldIdp.Infrastructure`, `BoldIdp.Contracts` and `BoldIdp.SharedKernel`. The server starts it with `AddApplication()` and `AddInfrastructure(configuration)`.
- A prototype started the same code inside another app and read an invoice. It gave the same 12 fields and values as the server. It covers upload, status and extraction only, without a caller.
- Built so far: `AddBoldIdp`, `BoldIdpOptions`, `BoldIdpCaller`, `BoldIdpRole`, the exceptions, and in `IBoldIdpClient` the methods below.

| Group | Methods built |
|---|---|
| `Documents` | `UploadAsync`, `ListAsync`, `GetAsync`, `GetRepositoryAsync`, `GetHomeAsync`, `GetConfidencesAsync`, `GetRecentAsync`, `GetStatusAsync`, `GetFieldsAsync`, `GetFieldListAsync`, `GetSummaryAsync`, `GetDetailsAsync`, `GetClassificationAsync`, `ChangeTypeAsync`, `GetOcrTextAsync`, `GetContentInfoAsync`, `OpenFileAsync`, `GetHistoryAsync`, `ExportHistoryAsync`, `ExportDataAsync`, `ReprocessAsync`, `ReprocessManyAsync`, `ReprocessGroupAsync`, `CountReprocessGroupAsync`, `DeleteAsync`, `DeleteManyAsync`, `GetViewerMetadataAsync`, `GetViewerWorkspaceAsync`, `GetReviewWorkspaceAsync`, `GetDashboardSummaryAsync`, `GetDashboardAsync`, `GetJobProgressAsync` |
| `Reviews` | `ListAsync`, `GetStatsAsync`, `GetAsync`, `ValidateAsync`, `LockAsync`, `KeepLockAsync`, `UnlockAsync`, `SaveDraftAsync`, `ChooseSchemaAsync`, `ApproveAsync`, `RejectAsync`, `ListReviewersAsync`, `AssignAsync`, `ReassignAsync`, `GetHistoryAsync`, `GetAuditAsync`, `ExportAuditAsync` |
| `Exports` | `ListAsync`, `GetAsync`, `GetHistoryAsync`, `GetAttemptsAsync`, `GetDocumentStatusAsync`, `GetMonitoringAsync`, `ExportDocumentAsync`, `RetryAsync` |
| `Destinations` | `ListAsync`, `ListByTypeAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `CountWaitingExportsAsync`, `DeleteAsync`, `TestAsync`, `TestUnsavedAsync`, `SendSampleAsync`, `ListPreviewDocumentsAsync`, `GetPreviewValuesAsync`, `DiscoverColumnsAsync`, `ListTablesAsync`, `InspectTablesAsync`, `ListInboxAsync`, `DeliverAsync`, `ListTypesAsync`, `ListDeliveryModesAsync` |
| `EnvironmentVariables` | `ListAsync`, `SaveAsync`, `UpdateAsync`, `DeleteAsync` |
| `EmailSources` | `GetSettingsAsync`, `StartSignInAsync`, `FinishSignInAsync`, `GetSignInResultAsync`, `ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `PauseAsync`, `ResumeAsync`, `CheckNowAsync`, `ReconnectAsync`, `TestAsync`, `ListFoldersAsync`, `ListActivityAsync` |
| `SftpSources` | `GetSettingsAsync`, `ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `PauseAsync`, `ResumeAsync`, `CheckNowAsync`, `TestAsync` |
| `FolderSources` | `GetSettingsAsync`, `ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `PauseAsync`, `ResumeAsync`, `CheckNowAsync`, `TestAsync`, `BrowseAsync` |
| `ApiSources` | `GetSettingsAsync`, `ListAsync`, `GetAsync`, `ListRequestsAsync`, `CreateAsync`, `UpdateAsync`, `EnableSigningAsync`, `DisableSigningAsync`, `RegenerateKeyAsync`, `RevokePreviousKeyAsync`, `RegenerateSigningSecretAsync`, `RevokePreviousSigningSecretAsync`, `EnableAsync`, `DisableAsync`, `DeleteAsync`, `ReceiveAsync`, `GetReceivedStatusAsync` |
| `OtherSources` | `ListAsync`, `ListByTypeAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `TestAsync`, `ListTypesAsync`, `ListSignInMethodsAsync`, `TestMailboxAsync`, `ListMailboxFoldersAsync`, `ActivateEmailAsync`, `PauseEmailAsync`, `CheckEmailNowAsync`, `ListEmailRunsAsync`, `TestOneDriveAsync`, `ListOneDriveFilesAsync` |
| `Schemas` | `ListAsync`, `GetAsync`, `GetClientValidationAsync`, `GetReadmeAsync`, `GetUsageAsync`, `ListReprocessingAsync`, `CreateAsync`, `PreviewChangeAsync`, `SaveAsync`, `SaveClassifierAsync`, `DuplicateAsync`, `DuplicatePartsAsync`, `GetDuplicateTemplateAsync`, `EnableAsync`, `DisableAsync`, `DeleteAsync`, `RestoreAsync`, `ResetAsync`, `ValidateAsync`, `RunRulesAsync`, `RunTestsAsync`, `GetTestResultsAsync`, `PreviewDocumentationAsync`, `ExportAsync`, `EstimateExportAsync`, `ValidateExportAsync`, `ImportAsync`, `ValidateImportAsync`, `AnalyzeImportAsync`, `ConfigureImportAsync`, `FindImportConflictsAsync`, `ListForAdministrationAsync`, `GetForAdministrationAsync`, `ListArchivedAsync`, `ListOfUserAsync`, `EnableManyAsync`, `DisableManyAsync`, `DeleteManyAsync`, `RestoreManyAsync`, `PurgeAsync`, `ChangeOwnerAsync`, `GetStatisticsAsync`, `GetSystemHealthAsync`, `RunMaintenanceAsync` |
| `Users` | `ListAsync`, `GetAsync`, `ListSchemaOptionsAsync`, `CreateAsync`, `UpdateAsync`, `DisableAsync`, `EnableAsync`, `ResendInvitationAsync`, `CreateInvitationLinkAsync`, `SendPasswordResetAsync`, `CreatePasswordResetLinkAsync`, `DeleteAsync` |
| `Ai` | `GetSettingsAsync`, `SaveSettingsAsync`, `TestSettingsAsync`, `GetUsageAsync` |
| `Monitoring` | `GetSummaryAsync`, `GetTimeseriesAsync`, `GetCorrectionsAsync`, `GetSourceSharesAsync`, `GetPipelineAsync`, `GetOverviewAsync`, `GetSchemaHealthAsync`, `GetErrorsAsync`, `ExportErrorsAsync` |
| `AdminAudit` | `ListAsync` |
| `Health` | `CheckAsync` |
| `Auth` | `LoginAsync`, `LogoutAsync`, `GetSessionAsync`, `InspectInvitationAsync`, `AcceptInvitationAsync`, `RequestPasswordResetAsync`, `InspectPasswordResetAsync`, `ResetPasswordAsync` |

## Requirements

### 1. Projects

| Project | Role | Published |
|---|---|---|
| Shared core (the five projects above) | All business rules | No, its files are inside the package |
| `BoldIdp.Hosting` (new) | C# methods for other apps | **Yes, the only one** |
| `BoldIdp.Server` | Controllers, sign-in handlers, middleware and start-up code (`ServerApp`), moved from `BoldIdp.Api` | No |
| `BoldIdp.Api` | Small start-up program that runs `BoldIdp.Server`. Name and Docker entry point stay | No |

- `BoldIdp.Hosting` and `BoldIdp.Server` both reference the shared core. Neither references the other.
- The moved code keeps its namespaces `BoldIdp.Api.*`, because log settings can name them. `BoldIdp.Api` keeps the settings files, the user secrets and the Docker entry point, and holds no other code. `ServerStructureTests` checks this, because the security rules of `SecurityRulesTests` look only in `BoldIdp.Server`.
- Logic that was inside controllers is in the shared core, so both use it: destinations (`DestinationService`), environment variables (`EnvironmentVariableService`), the history file (`DocumentHistoryExport`), the download right (`ViewerRights`), sources of the earlier design (`IntegrationSourceService`), schema packages (`SchemaPackageEditor`, `SchemaPackageZip`), the health checks and the licence start-up (`BoldIdp.Application.Health`).
- Not built yet: MediatR is replaced by an internal dispatcher. It keeps the order of the checks: validation, review scope, document scope (D6).

### 2. Start-up

```csharp
builder.Services.AddBoldIdp(o =>
{
    o.SignIn              = BoldIdpSignIn.App;      // or BoldIdpSignIn.BoldIdp
    o.DatabaseProvider    = "PostgreSql";           // or "SqlServer"
    o.ConnectionString    = config["BoldIdp:Database"];
    o.StorageProvider     = "Local";                // or S3, AzureBlob, GoogleCloudStorage
    o.StorageRootPath     = "/data/bold-idp";
    o.SecretEncryptionKey = config["BoldIdp:Key"];
    o.Settings["Syncfusion:LicenseKey"] = config["Syncfusion:Key"];
});
```

- `o.Settings` accepts any other server setting by its existing name (SV-FOUNDATION section 8).
- `SignIn` has no default. The app must choose.
- Bold IDP services are kept apart from the app's own services. The app sees only `IBoldIdpClient`.
- Background work (reading documents, exports, source polling) runs inside the team's app and stops with it.
- The app does not start when `SignIn`, the database settings or the secret key is missing or wrong. The message names the setting. `InMemory` is accepted only in the Development environment.
- Each app has its own database. It does not share one with a running Docker server.

### 3. The caller

Every method that acts for a user takes a `BoldIdpCaller` first. The methods are the same for both login ways; only the way to create the caller differs.

**Way A: the app signs users in** (`BoldIdpSignIn.App`)

```csharp
var caller = BoldIdpCaller.FromApp(
    userId: priyaId,                                  // GUID, always the same for this user
    name:   "Priya",
    roles:  [BoldIdpRole.ManualReviewOperator()]);    // all schemas

// Limited to one schema:
//      roles: [BoldIdpRole.ManualReviewOperator("invoice-package-id")]

await idp.Reviews.AssignAsync(supervisor, reviewId, priyaId, rowVersion);
```

- The app signs the user in and chooses the roles. Bold IDP trusts both, and still checks what each role may do.
- `userId` must be a GUID that is not empty. `name` and at least one role are required. An unknown role is refused.
- `BoldIdpRole.Parse(name, schemaIds)` makes a role from a name in the app's own user table. An empty schema list is refused. It never means "all schemas".
- No Bold IDP user is created. `idp.Auth` and `idp.Users` throw `BoldIdpNotAvailableException`.
- Bold IDP cannot check that the person a review is assigned to exists or may review it. The app checks this.
- A role change applies from the next call, because the role comes with every call.

**Way B: Bold IDP signs users in** (`BoldIdpSignIn.BoldIdp`)

```csharp
var login = await idp.Auth.LoginAsync(email, password, clientIpAddress);
// The app keeps login.AccessToken, for example in a secure, HTTP-only cookie.

var caller = BoldIdpCaller.FromSession(accessToken);
await idp.Reviews.LockAsync(caller, reviewId);
```

- The rules of SV-AUTH apply unchanged: 8 hour session, password rules, invitations, disabled users, and always one active administrator.
- The token is checked on every call, so a disabled user or a changed role takes effect as in the server.
- The first administrator comes from `Identity:BootstrapAdmin`.
- `App:PublicUrl` is the address of the team's app. The app provides the pages that invitation and password reset links open.
- The server limits sign-in attempts to 20 a minute per address in its web layer. The library applies the same limit, using the address the app passes.

**Both ways**

- The two ways cannot be mixed. A caller of the other kind is refused.
- A missing caller is refused. Today, code that runs without a caller is not limited to any schema. That stays true only for Bold IDP's own background work.
- The caller's ID and name are written to the history. The uploader is the caller, never a value from the form.

### 4. Permissions

The server checks permissions on its web addresses. The library does not pass through them, so it checks the same permission itself before it runs a method.

| Role | May do |
|---|---|
| Tenant Administrator | Everything |
| Schema Designer | Read and manage schemas and integrations, analytics |
| Document Processor | Upload documents, change the document type |
| Manual Review Operator | Read and work on reviews |
| Processing Supervisor | Read, work on and assign reviews, review history, override rules, change the document type, analytics |

- `RolePermissionMap` stays the only place that says what a role may do.
- Every library method names its permission. It is the permission of the matching route in `openspec/architecture/Server-Api-Map.md`, or "signed in" where the route says so.
- Files, and the history of a document as a file, may be downloaded only by a Tenant Administrator, a Manual Review Operator and a Processing Supervisor, as in the server (`ViewerRights`).
- Schema limits work as in S-MR. An item outside the caller's schemas is reported as not found.

### 5. Methods

`IBoldIdpClient` has one group for each area. Request and response types are the existing ones where they contain no web types.

| Group | Covers | Same as route |
|---|---|---|
| `Documents` | Upload, status, lists, fields, text, file, history, change type, reprocess, delete, data export, dashboard | `/documents`, `/dashboard`, `/processing/jobs` |
| `Reviews` | Queue, workspace, validate, lock, keep lock, unlock, save draft, approve, reject, assign, audit | `/reviews` |
| `Exports` | List, details, attempts, retry, monitoring | `/exports` |
| `Destinations` | Create, change, test, preview, deliver, database tables | `/integrations/destinations` |
| `EnvironmentVariables` | List, create, change, delete | `/integrations/environment-variables` |
| `EmailSources` | Microsoft 365 and Gmail mailboxes, sign-in to a mailbox, activity of email, folder and SFTP sources | `/email-sources`, `/source-activity` |
| `FolderSources`, `SftpSources` | Folders on the computer and on SFTP servers | `/folder-sources`, `/sftp-sources` |
| `ApiSources` | Sources for other systems, their keys, and receiving a document | `/api-sources`, `/inbound` |
| `OtherSources` | Sources of the earlier design: SharePoint, OneDrive, older email sources | `/integrations/sources`, `/integrations/email`, `/onedrive` |
| `Schemas` | Packages, fields, rules, classifier, mapping, designer, import, export, administration | `/schema-packages`, `/admin/packages`, `/admin/system`, `/admin/users/{userId}/packages` |
| `Ai` | Settings, connection test, usage | `/ai` |
| `Monitoring` | Analytics, pipeline, overview, errors | `/analytics`, `/monitor` |
| `AdminAudit` | Administrator actions | `/admin/audit-logs` |
| `Health` | Whether Bold IDP is ready | `/health` |
| `Auth` (way B only) | Log in, log out, session, invitation, forgotten and reset password | `/auth` |
| `Users` (way B only) | List, invite, change, disable, enable, delete, reset password | `/admin/users` |

**Older routes.** `/documents/{id}/review` has newer replacements, the `Reviews` methods. `/integrations/sources`, `/integrations/email` and `/onedrive` do things the newer sources do not, so the library offers them in `OtherSources`. All of them stay in the server.

**Schema changes.** The server has one route for each part of a schema package. The library has one method, `Schemas.SaveAsync`, which takes any of these changes as a `PackageArtifactChange`, and `Schemas.GetAsync`, which returns all parts. `RouteCoverageTests` lists every route and its method.

**Left out on purpose.** `/email-sources/{id}/simulated-messages`, a hidden test tool that works only in development, and `/`, which opens the API pages.

**Example: approve an invoice**

```csharp
var opened = await idp.Reviews.LockAsync(caller, reviewId);
// While the page is open, repeat about every 30 seconds:
await idp.Reviews.KeepLockAsync(caller, reviewId, opened.SessionId!.Value, opened.LockGeneration!.Value);

await idp.Reviews.ApproveAsync(caller, reviewId, new ApproveReview
{
    RowVersion     = opened.RowVersion,
    SessionId      = opened.SessionId,
    LockGeneration = opened.LockGeneration
});
```

The review rules are those of SV-REVIEW: only one person holds the lock, all needed fields are resolved, and a stale `RowVersion` is refused. Approval starts the exports, as in the server. When the same page is opened again, for example after a refresh, the app passes the `SessionId` and `LockGeneration` it already had to `LockAsync`. Without them, a second window of the same person is refused.

### 6. What replaces the browser parts

| In the server | In the library |
|---|---|
| Login token sent in a web header | The app keeps the token and passes it in `BoldIdpCaller` |
| Microsoft or Google mailbox return page | The app provides the page and passes the returned values to `EmailSources.FinishSignInAsync` |
| Address where other systems send documents (`/inbound`) | The app provides the address and passes the request to `ApiSources.ReceiveAsync`, which checks the key and signature |
| File download | A stream with file name and type |
| Upload limits and allowed web origins | The app sets them. Bold IDP still checks file type and size |
| Swagger | Descriptions in the package |

### 7. Errors

| Exception | When | Server answer today |
|---|---|---|
| `BoldIdpSignInRequiredException` | No caller, or the session has ended | 401 |
| `BoldIdpForbiddenException` | The role does not allow it | 403 |
| `BoldIdpNotFoundException` | Not there, or outside the caller's schemas | 404 |
| `BoldIdpConflictException` | Someone changed it first, or the state does not allow it | 409 |
| `BoldIdpValidationException` | Wrong input; lists the fields. For a new SFTP server the fields `hostKey` and `hostKeyStatus` hold the key a person must accept | 400, 422 |
| `BoldIdpLockedException` | Another user holds the review; says who and until when | 423 |
| `BoldIdpTooManyAttemptsException` | Too many attempts to sign in, or to open an invitation or password link | 429 |
| `BoldIdpNotAvailableException` | The method does not belong to the chosen login way | none |

- All share the base class `BoldIdpException`.
- A failed login gives the same message whatever the reason, except for a disabled user with the correct password (SV-AUTH).
- No password, token or secret appears in a message or log.

### 8. The Docker server

- Routes, request and response bodies, status codes, permissions, settings, database tables, stored files and background work do not change. The only exceptions are the fixes approved under D7.
- The library needs no new database table. If one becomes necessary, it is a new decision.
- The Dockerfile gains the line that copies the new project file. The image name, port, settings and entry point stay.

### 9. Order of work

| Phase | Work | Finished when |
|---|---|---|
| 1. Trial | Packaging into one file, the caller, both login ways, one invoice from upload to export | AC-1, AC-2, AC-4 and AC-5 pass for the methods built, on Windows and Linux |
| 2. Convert | Server structure, then documents, reviews, exports, then sources, schemas, users, AI, monitoring | Every method in section 5 exists |
| 3. Test | Both databases, all storage types, server comparison | All acceptance criteria pass |
| 4. Release | Guide, sample app, package feed | The AI SDK team runs the sample |

Phase 4 so far: the guide is `docs/guides/Hosting-Library-Guide.md`, the sample app is `samples/BoldIdp.Hosting.Sample`, and `dotnet pack src/BoldIdp.Hosting -c Release -o artifacts/packages` makes the package. The package is not published, and the AI SDK team has not run the sample yet.

The current estimate for all four phases is 96 to 148 working days for one developer. Support for two login ways was not estimated separately. Phase 1 checks this number before phase 2 starts.

### API Documentation Requirements

Every public class, method, property, constructor and exception in `BoldIdp.Hosting` has XML documentation: what it does, the permission it needs, and the exceptions it throws. Types that are not meant for the team's app are internal.

## Assumptions

- One organisation per app (ST-001).
- The app's users have, or can be given, a fixed GUID.
- SV-FOUNDATION says that several instances may share one database for documents, reviews and exports, but not for source polling. The code agrees: a review lock is part of the review stored in the database, and an old version of a review cannot be saved. The note in the feasibility report that locks need a single server is wrong; it came from `InMemoryReviewLockRepository`, which nothing uses. Not tested with two running instances; until then, plan for one.

## Decisions

Approved on 2026-12-31:

- **D5** Internal teams first.
- **D6** Replace MediatR, so that apps with MediatR 12 or later can use the package.
- **D7** Fix SG-06 (documents readable by ID outside the caller's schemas) and SG-20 (typed destination passwords readable by any signed-in user) before the first release. The server's answers change in those cases. Done on 2026-12-31 (T-007): SG-06 is fixed in the shared core, for the server and the library. SG-20 turned out to be fixed before this work; the gap list was out of date.

## Open Decisions

- **D8** Syncfusion licence terms for use inside another app. Product owner, needed before release.

## Acceptance Criteria

- **AC-1** A new .NET 10 app with only `BoldIdp.Hosting` installed uploads, reviews, approves and exports an invoice. No Bold IDP server is running.
- **AC-2** The same invoice gives the same fields and values through the server and the library.
- **AC-3** The app's own pages, sign-in and services behave the same with and without the library.
- **AC-4** Way A: each of the five roles can call exactly the methods its permissions allow. A call without a caller, without a role or with an unknown role is refused.
- **AC-5** Way B: login, logout, invitation, password reset and user management follow SV-AUTH. A disabled user's next call in the same app is refused.
- **AC-6** A caller of the other login way is refused.
- **AC-7** A test compares the permission of every library method with the matching server route and fails on a difference or a missing entry.
- **AC-8** A caller limited to one schema gets "not found" for reviews and exports of another schema. After D7 this also holds for every document method.
- **AC-9** The history of a review approved through the library names the caller, in both ways.
- **AC-10** With a required setting missing, the app does not start and the message names the setting.
- **AC-11** The package works in an app that also uses MediatR 12 or later.
- **AC-12** Server: the OpenAPI description is the same before and after, apart from D7, and all existing unit, integration and architecture tests pass.
- **AC-13** Server: the Docker image builds and starts with existing settings, and the current client can upload, review and export.
- **AC-14** AC-1 passes on Windows and Linux, with PostgreSQL and SQL Server.
- **AC-15** Every server route is listed as a library method, as a replacement in section 6, or as an older route with its newer method. Every library method has a test that expects it to work.

Status after phase 3, the tests (Windows; `InMemory`, PostgreSQL 18.1 and SQL Server LocalDB):

| Criterion | Status | Evidence |
|---|---|---|
| AC-1 | PASS | Sample app with only the package installed: PDF and image, both login ways, data as a file. On PostgreSQL and SQL Server too, in both login ways. `RealDatabaseTests`: an approved invoice arrives in a table of a PostgreSQL and a SQL Server destination, and everything is still there after a restart. Delivery to a real REST address or SFTP server NOT RUN |
| AC-2 | PASS for one PDF | `InvoiceFlowTests` compares the data with the server |
| AC-3 | PASS | `AppUnchangedTests`: the same answers and headers for the app's own pages and cookie sign-in with and without the library; only the client, its runtime and one hosted service are added |
| AC-4 | PASS | `PermissionTests` calls every method that needs a caller as each role, except `Auth` and `Users`, which do not work in way A; `CallerTests` |
| AC-5 | PASS | `CallerTests`; `UserTests`: invitation, first password, password reset, disable, enable, delete. Sending the emails NOT RUN |
| AC-6, AC-10 | PASS | `CallerTests` |
| AC-7 | PASS | `PermissionTests` reads the running server's routes |
| AC-8 | PASS | `InvoiceFlowTests`, `ReviewTests`, `ExportTests`; `DocumentScopeTests` calls every method with a document ID and the dashboards |
| AC-9 | PASS | `InvoiceFlowTests` |
| AC-12 | PASS | 278 operations identical; 3128 unit (with the 74 that need a real database), 464 integration (6 cross-tenant ones skipped, out of scope) and 36 architecture tests pass (32 of the 36 are the ones from before). After the move to `BoldIdp.Server`: API description byte for byte the same, and 548 answers of the original server and the new one the same (every operation except the changing sign-in ones, signed out and as administrator, without documents in the database). For the logic moved out of the controllers, 108 further steps with destinations, environment variables and a document gave the same answers, and 273 further steps for the older sources, schema packages and package administration (apart from the size of a zip file, which changes with random IDs). The Docker build steps were replayed without Docker; the image itself NOT RUN. On PostgreSQL and SQL Server the old and the new server also gave the same answers (548 requests and 381 steps each). The new server opened a database and files written by the old one, and the old one those of the new one, without a difference. S3 and Azure Blob: same behaviour against a small stand-in, not the real services |
| AC-15 | PASS | `RouteCoverageTests`: all routes of the server; it also checks that a replacing method never lets a role do more than the route. `MethodCoverageTests`: all 228 methods. The OCR engine and outside services (mailboxes, OneDrive, SFTP, mail server, AI service, in-memory runs of a database destination) are stand-ins there |
| AC-13 | Image NOT RUN, client PASS | No Docker on the build computer. The current client, built from source, ran in a browser against the new server on PostgreSQL: sign-in, upload, review, approve and the main pages, without a failed request. The export was requested at the address the client uses, not by its button |
| AC-14 | PASS on Windows, Linux NOT RUN | All 70 library tests pass on PostgreSQL and on SQL Server. Once, `DocumentTests.Every_view_of_a_document_is_the_same_as_the_server_gives` failed on PostgreSQL: two history events written at almost the same moment were in the other order; four single runs and a second full run passed |
| AC-11 | NOT RUN | Needs D6 |

The guide was followed from an empty folder with only the package file: its first example, review, approval and export ran as written, a REST destination was added, and all its code compiles.

Also NOT RUN: Google Cloud Storage, real mailboxes, OneDrive, SFTP servers, a real AI service, sending the emails, several instances on one database.

## Traceability

| Requirement | Acceptance criteria |
|---|---|
| R1 One package | AC-1 |
| R2 Every feature | AC-15 |
| R3 One core | AC-2 |
| R4 App unchanged | AC-3 |
| R5 Works beside other libraries | AC-11 |
| R6 Two login ways | AC-4, AC-5, AC-6 |
| R7 Caller required | AC-4 |
| R8 Same permissions | AC-4, AC-7, AC-8 |
| R9 Real user in history | AC-9 |
| R10 Server unchanged | AC-12, AC-13 |
| R11 Platforms | AC-14 |
| R12 Clear start-up errors | AC-10 |
| R13 Documentation | API Documentation Requirements |

Related specifications: SV-FOUNDATION, SV-AUTH, S-MR, SV-DOCUMENTS, SV-PIPELINE, SV-REVIEW, SV-EXPORT, SV-SCHEMA, SV-AI, S-009, ST-001, ST-011.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-31 | not assigned | not assigned | docs | First version, approved by the user. No code change. Tests NOT RUN | All |
| 2026-12-31 | T-001 | not assigned | feature | Phase 1, the trial: project `BoldIdp.Hosting`, one package, both login ways, 16 methods, sample app. Shared with the server: `CallerPrincipal`, the sign-in attempt limit and the upload size limit moved to `BoldIdp.Application` with the same values. `KeepLockAsync` also needs the lock generation. 31 library tests PASS on Windows; Linux, Docker and real databases NOT RUN | Status, Background, 3, 5, Assumptions, Acceptance Criteria |
| 2026-12-31 | T-002 | not assigned | feature | Phase 2, first part: the web layer moved from `BoldIdp.Api` to the new project `BoldIdp.Server`; `BoldIdp.Api` only starts it. Dockerfile copies one more project file. No change in routes, answers, settings or start command. In logs, the name of an action now ends in `(BoldIdp.Server)`. Docker image, Linux and real databases NOT RUN | Status, 1, Acceptance Criteria |
| 2026-12-31 | T-003 | not assigned | feature | Phase 2, second part: all methods for documents, reviews, exports, destinations and environment variables. Their logic moved from the controllers to the shared core; the answers of the server did not change. `ValidateAsync` also checks the schemas of the caller, which the server route does not (SG-29). 47 library tests PASS on Windows; Docker image, Linux, real databases, and real REST, SFTP and database destinations NOT RUN | Status, Background, 1, 4, 7, Acceptance Criteria |
| 2026-12-31 | T-004 | not assigned | feature | Phase 2, last part of the methods: sources, schemas, users, AI, monitoring, administrator actions and health. The logic of three controllers moved to the shared core; the answers of the server did not change. In one existing unit test, the namespace and the path of a moved file were changed, its checks were not. 65 library tests PASS on Windows; Docker image, Linux, real databases, mailboxes, SFTP servers, OneDrive and a real AI service NOT RUN | Status, Background, 1, 5, 6, 7, Acceptance Criteria |
| 2026-12-31 | T-005 | not assigned | test | Phase 3, the tests on Windows with PostgreSQL and SQL Server. Fixed in the library: on a real database, changing an older source that someone else changed first gave a raw error; it is now `BoldIdpConflictException`. Fixed in the server on the user's decision: SG-30, exporting the history of a review on PostgreSQL (see SV-REVIEW). Found in the server and recorded, not fixed: SG-31. 5 new library tests, 3 of them only with a database (`BOLDIDP_TEST_HOSTING_DATABASE`). Docker image, Linux and the real outside services NOT RUN | Acceptance Criteria |
| 2026-12-31 | T-006 | not assigned | docs | Phase 4: guide `docs/guides/Hosting-Library-Guide.md`; package version `0.2.0-preview` with a readme inside; sample app with a settings file, a launch file, a test invoice and `/health`. `PackageTests` checks that the sample and the guide name the current version. No server or library code changed. In memory on Windows: 68 library tests PASS (3 need a database and were skipped; run in T-005), 3054 unit, 464 integration and 36 architecture tests PASS. Real databases not run again. Docker image, Linux and publishing NOT RUN | Status, 9, Acceptance Criteria |
| 2026-12-31 | T-007 | not assigned | bugfix | D7: a document outside the schemas of the caller is "not found" in every method (see SV-DOCUMENTS). No change in the public methods. Tests on Windows: library 73 passed (3 need a database), unit 3054 passed (68 need a database), integration 465 passed (6 cross-tenant skipped), architecture 37 passed; the document tests of the library also on PostgreSQL 18 and SQL Server LocalDB, 12 passed on each. OpenAPI identical; 548 requests and 381 steps answered as before for users without a limit. Web client checked with two limited users. Package `0.2.0-preview` rebuilt, sample passed with both sign-in ways. Docker image and Linux NOT RUN | Status, Decisions, Acceptance Criteria |
| 2026-12-31 | T-008 | not assigned | bugfix | Both dashboards show and count only the documents of the caller's schemas (SG-32). The schema check of `ValidateAsync` is now in the shared core, for the server too (SG-29). No change in the public methods. Tests on Windows: library 74 passed (3 need a database), unit 3054 (68 need a database), integration 465 (6 skipped), architecture 38; scope and review tests also on PostgreSQL 18 and SQL Server LocalDB, 10 on each. OpenAPI identical; answers for users without a limit unchanged. Package `0.2.0-preview` rebuilt, sample passed. Docker image and Linux NOT RUN | Acceptance Criteria |
| 2026-12-31 | T-009 | not assigned | test | Every one of the 228 methods has a test that expects it to work; 94 had none. New: `SchemaManagementTests`, `SourceManagementTests`, `RemainingMethodTests`, stand-ins for outside services, and `MethodCoverageTests`, which fails when a method has no such test. No server code and no public method changed. The help text of `ImportAsync` was wrong: a name that is used already gets "Copy" added, it is not refused. Found and recorded, not fixed: SG-33. Tests on Windows: library 98 passed in memory (3 need a database), 101 on SQL Server LocalDB, 100 of 101 on PostgreSQL 18 (1 FAILED because of SG-33; it passed in 6 repeats); unit 3128 and integration 465 (6 skipped), with a database for the ones that need it; architecture 38. Package `0.2.0-preview` rebuilt, sample passed with both sign-in ways. Real outside services, Docker image and Linux NOT RUN | Acceptance Criteria |
