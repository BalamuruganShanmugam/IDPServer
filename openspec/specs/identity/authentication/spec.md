# Sign-in, Users and Admin Audit

Spec format: leaf-v3
Specification ID: SV-AUTH
Domain: identity
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

Built-in accounts. Roles, permissions and schema scopes are S-MR. The step-by-step build notes in `identity/S-010-IMPL/` are history. Client: C-AUTH and C-ADMIN in bold-idp.

Code: `src/BoldIdp.Application/Identity/`, `src/BoldIdp.Domain/Identity/`, `AuthController`, `UsersController`, `AdminAuditLogsController`.

## 1. Sessions

- `POST /auth/login` returns an opaque token. Only its hash is stored. Lifetime 8 hours, fixed in code (not a setting), not sliding.
- Each request re-reads the session and user through `AuthenticationCache`: at most 15 s old and cleared by any user change on the same instance. Another instance sees a change within 15 s.
- Role, status and password changes therefore apply without a new sign-in.
- Logout, disabling, deleting and a completed password reset revoke sessions.
- Every failed sign-in returns the same message, except a disabled user with the correct password, who is told the account is disabled.
- Passwords: PBKDF2, 310,000 iterations, fixed in code (not a setting). At least 8 characters with a letter and a digit.

## 2. Users

| Status | Meaning |
|---|---|
| Invited, Expired | link not used; expires after 14 days |
| Accepted | password set, never signed in |
| Active | signed in |
| Disabled | cannot sign in |

| Rule | Answer |
|---|---|
| Name up to 100, email up to 254, email unique among users that are not deleted | validation error on the field |
| At least one role; a schema-scoped role needs a schema or "all schemas" | field `roles` |
| Email can change only before acceptance; the change issues a new invitation | field `email` |
| Nobody disables or deletes their own account | conflict |
| The last active Tenant Administrator cannot be disabled, deleted or lose the role | conflict |
| Resend and copy link only for Invited or Expired | conflict |
| Reset only for users who have set a password | conflict |

All writes run inside `UserMutationGate`, one at a time per instance. The unique email index protects across instances; the last-administrator rule does not.

`PUT /admin/users/{id}` replaces the whole role list, including schema limits. The server cannot tell an intended "all schemas" from a client that always sends it (client gap CG-04).

## 3. Links

| Link | Lifetime | Notes |
|---|---|---|
| Invitation | 14 days | a new one invalidates the old one |
| Forgot password | 1 hour | at most one mail per minute; the answer is always the same |
| Reset by administrator, mailed or copied | 24 hours | the old password works until the new one is set |

Mail is sent through SMTP when `Email:Host` and `Email:Username` (an email address, also the sender) are set, always with TLS; otherwise the link is logged and `InvitationDelivery` says so.

## 4. Admin audit

`AdminAuditLog` is the only writer. Categories: User, Security, Schema, Permission, Document. `GET /admin/audit-logs?category&page&pageSize` (50, at most 100), newest first; an unknown category means all. Not recorded: destination and environment variable changes, email, folder and SFTP source changes (SG-12).

This is separate from the document history (S-HIST) and the signed review audit (SV-REVIEW).

## Acceptance Criteria

- AC-1 No token or password appears in the database in clear text.
- AC-2 A disabled user's next request on the same instance is 401.
- AC-3 The tenant always keeps one active administrator.

Tests: `tests/BoldIdp.UnitTests/Identity/`, `tests/BoldIdp.IntegrationTests/AuthApiTests.cs`, `UsersApiTests.cs`, `AdminAuditLogsApiTests.cs`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
