# S-010-IMPL Server (bold-idp-server): implementation spec

Version 1.0 · 2026-11-26 · Counterpart: `bold-idp/openspec/specs/identity/S-010/README.md`

This spec adds built-in sign-in to the Bold IDP server. Every file is given in full (new files) or as exact find-and-replace steps (existing files), so the work is copying, not designing. Follow it exactly and the solution builds and its tests pass.

| Feature | What it does |
| --- | --- |
| Email and password sign-in | `POST /auth/login` returns an opaque bearer token (8 hours). Only a SHA-256 hash of the token is stored. Passwords are hashed with PBKDF2 (310 000 iterations). |
| Roles and permissions | Five roles: Tenant Administrator, Schema Designer, Document Processor, Manual Review Operator, Processing Supervisor. The three operational roles can be limited to selected schemas. Permissions are sent to the client at sign-in. |
| User administration | Admin › Users: invite, edit, disable, enable, delete, resend invitation, copy invitation link. The last active Tenant Administrator cannot be removed, disabled or demoted. |
| Invitations by email | The invitation (valid 14 days) is sent by SMTP when `Email` is configured. Without SMTP the link is written to the log and can be copied in the UI. |
| Forgot password / admin reset | Self-service link valid 1 hour, admin-issued link valid 24 hours, 1 minute between requests. The answer never reveals whether an email exists. |
| Admin audit log | Records user changes, sign-in and sign-out, password resets and schema Created / Updated / Cloned / Published / Deleted. |
| Bootstrap administrator | Created at start-up from `Identity:BootstrapAdmin` when no user exists. Development: john@bold-idp.local / demo1234. |

Storage is **in memory**: users, sessions and audit events clear when the server restarts (the bootstrap administrator is created again).

## 1. Starting point

Use the repository as it was **before** sign-in was added. Check all of these before you start. If any check fails, stop and report it; do not continue.

1. The folders `src/BoldIdp.Domain/Identity`, `src/BoldIdp.Application/Identity` and `src/BoldIdp.Infrastructure/Identity` either do not exist or are empty (no files at any depth).
2. `src/BoldIdp.Api/Program.cs` contains these lines exactly once:
   `builder.Services.AddAuthentication("Placeholder")` and
   `builder.Services.AddAuthorization(options => { options.AddReviewPolicies(); options.AddSchemaPolicies(); });`
3. `src/BoldIdp.Api/MockContracts/MockContractControllers.cs` contains `public sealed class AuthController : ControllerBase` exactly once.
4. None of these files exist: `src/BoldIdp.Api/Authentication/SessionAuthenticationHandler.cs`, `src/BoldIdp.Api/Controllers/AuthController.cs`, `src/BoldIdp.Api/Controllers/UsersController.cs`, `src/BoldIdp.Api/Controllers/AdminAuditLogsController.cs`, `tests/BoldIdp.UnitTests/Identity/AuthServiceTests.cs`, `tests/BoldIdp.IntegrationTests/AuthApiTests.cs`.

No NuGet package or `.csproj` change is needed (email uses `System.Net.Mail`).

## 2. Rules for the implementing agent

1. Follow this repository's `AGENTS.md` process (task id, branch `IDP-<ID>`, Context Gate) before touching `src/**`.
2. Do the parts in order, Part 1 to Part 8, and the files inside each part in order.
3. **CREATE**: make the file (and any missing folders) and write the content exactly as given: every line, same names, same order, same comments. Do not shorten, summarise, reformat, add or remove `using` lines, or write `...`.
4. **EDIT**: each step quotes text that appears exactly once in the file. Replace it with the given text, or insert the given lines directly after or before it, exactly as the step says. Change nothing else in that file. Do the steps in order; a later step's text may include text written by an earlier step. If the text is not found exactly once, stop and report.
5. Keep the file's existing line endings (the repository uses CRLF).
6. Do not change any file that is not listed. Do not "fix" or "improve" anything.
7. Each CREATE states the expected number of lines. After writing a file, check its line count matches. A shorter file means content was lost: write it again.
8. Do not build between parts. Part 1 refers to classes that later parts create, so the build only succeeds after Part 6.
9. Never put a real password, SMTP password or any other secret into a file. Secrets are set with user-secrets or environment variables (section 6). The only password in this spec is the development bootstrap password `demo1234` in `appsettings.Development.json`.

## 3. Parts

| Part | File | Content | Files |
| --- | --- | --- | --- |
| 1 | `part-01-wiring-edits.md` | Edits to 8 existing files: Program, registrations, test identity, settings, mock controller, schema audit | 8 |
| 2 | `part-02-domain-users.md` | Domain: roles, statuses, rules, messages, `TenantUser` | 7 |
| 3 | `part-03-application-contracts.md` | Abstractions, settings, permissions, audit log, DTOs, email text | 10 |
| 4 | `part-04-application-services.md` | User administration, sign-in, password reset, bootstrap, registration | 5 |
| 5 | `part-05-infrastructure.md` | In-memory stores, PBKDF2, tokens, SMTP and log email senders | 8 |
| 6 | `part-06-api.md` | Session authentication handler, Auth / Users / Audit controllers | 4 |
| 7 | `part-07-unit-tests.md` | Unit tests | 9 |
| 8 | `part-08-integration-tests.md` | API tests | 6 |

Total: 49 new files and 8 edited files.

## 4. Verify

Run from the repository root:

```powershell
dotnet build BoldIdp.Server.sln
dotnet test BoldIdp.Server.sln
```

- The build must finish with **0 errors**.
- All tests in `tests/BoldIdp.UnitTests/Identity/` (177 tests) and the new integration classes `AuthApiTests`, `UsersApiTests`, `AdminAuditLogsApiTests`, `SchemaAuditApiTests`, `IdentityRegistrationTests` (41 tests) must pass. Existing tests must still pass.
- Known failure that is **not** caused by this spec: `ApiSmokeTests.Uploaded_Document_Should_Open_Review_Workspace` fails on some machines before and after this change. Record it, do not try to fix it.
- If the build fails, compare the file named in the first error with its part, line by line. The usual cause is a file that was not copied completely or an EDIT step that was skipped. Do not redesign code to make it compile.
- Following the repo rules, if a gate fails or cannot run, stop and ask the user. `NOT RUN` is never `PASS`.

Quick run check (Development): start `dotnet run --project src/BoldIdp.Api`, then:

| Request | Expected |
| --- | --- |
| `POST https://localhost:56432/api/v1/auth/login` with `{"email":"john@bold-idp.local","password":"demo1234"}` | 200 with `token`, `expiresAt`, `user` (roles `["TenantAdmin"]`) |
| `GET /api/v1/auth/session` with `Authorization: Bearer <token>` | 200, same user |
| Same login with a wrong password | 401 problem+json "Email or password is incorrect." |
| `GET /api/v1/admin/users` with the bearer token | 200, list containing John |

## 5. Spec sync

If this repository keeps an identity behaviour spec, add one row to its `# Implementation Log` with your task id, today's date, `S-010-IMPL applied` and your gate results. Do not create a new behaviour spec.

## 6. Configuration after merge (not code)

Set secrets with user-secrets in development and as environment variables (`__` instead of `:`) on servers. Never commit them.

| Key | Default | Meaning |
| --- | --- | --- |
| `Identity:AllowPlaceholderAuthentication` | `false` (`true` in Development) | Requests without a bearer token use the development `X-User-*` test identity. Must stay `false` in production. |
| `Identity:InvitationBaseUrl` | `""` (`http://localhost:5173` in Development) | Client address used in invitation and reset links. |
| `Identity:SessionLifetimeHours` | `8` | Bearer token lifetime. |
| `Identity:PasswordIterations` | `310000` | PBKDF2 iterations. |
| `Identity:BootstrapAdmin:Name` / `Email` / `Password` | empty | First administrator, created only when no user exists. |
| `Email:Host` / `Port` / `EnableSsl` | `""` / `587` / `true` | SMTP server. Empty host = no email; links go to the log. |
| `Email:Username` / `Password` | empty | SMTP sign-in (set as a secret). |
| `Email:FromAddress` / `FromName` / `TimeoutSeconds` | `""` / `Bold IDP` / `30` | Sender and timeout. `FromAddress` is required when `Host` is set. |

Local email test: run smtp4dev (`Host` `localhost`, `Port` `25`, `EnableSsl` `false`) and open its web page to see the messages.

## 7. API added

All routes are under `/api/v1`. Errors are `application/problem+json`.

| Route | Access | Purpose |
| --- | --- | --- |
| `POST /auth/login` | anonymous | Sign in; returns token and user |
| `POST /auth/logout` | signed in | End the session |
| `GET /auth/session` | signed in | Current user (used to restore and refresh) |
| `POST /auth/invitations/inspect`, `POST /auth/invitations/accept` | anonymous | Check an invitation token; set name and password |
| `POST /auth/forgot-password` | anonymous | Send a reset link (always 202) |
| `POST /auth/password-reset/inspect`, `POST /auth/reset-password` | anonymous | Check a reset token; set a new password |
| `GET/POST /admin/users`, `GET/PUT/DELETE /admin/users/{id}` | `Admin.Users.Manage` | User list and CRUD |
| `GET /admin/users/schema-options` | `Admin.Users.Manage` | Schemas for role scoping |
| `POST /admin/users/{id}/disable`, `/enable` | `Admin.Users.Manage` | Status |
| `POST /admin/users/{id}/resend-invitation`, `/invitation-link` | `Admin.Users.Manage` | Send again / copy link |
| `POST /admin/users/{id}/reset-password`, `/password-reset-link` | `Admin.Users.Manage` | Admin password reset (email / copy link) |
| `GET /admin/audit-logs` | `Admin.Audit.Read` | Admin audit log |

`Admin.*` permissions belong to the Tenant Administrator only.

## 8. Known limits (by design)

- In-memory storage: everything except configuration clears on restart. One server instance only.
- No single sign-on (SSO) and no multi-factor authentication.
- No account lock-out after failed sign-ins.

## 9. Order with other specs

Apply S-010-IMPL **before** S-009-IMPL version 1.1 (email and folder intake). S-009 v1.1 checks that sign-in is present.

## 10. Commit

`<ID>: S-010-IMPL built-in sign-in, user administration, invitations and password reset`
