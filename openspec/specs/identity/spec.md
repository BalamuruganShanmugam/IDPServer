# Multi-Role Access (server)

Spec format: leaf-v3
Specification ID: S-MR
Domain: identity
Repository: server (client counterpart: bold-idp `openspec/specs/identity/multi-role/spec.md`)
Work item: IDP-273473
Status: IMPLEMENTED (partial S-5, see follow-up)

One user can hold several roles. Effective permissions are the union of what all of the user's roles grant. For each permission, the schemas the user may act on are the union of the schemas of the roles that grant it. The server checks permissions, never role names.

Source: Multi-Role User Management – Refined Requirements v1.1 (FR-005, FR-006, FR-008, FR-011, FR-013, NFR-05). The open decisions use the recommendations in that document: D-01 enforce scope in Phase 1, D-02 show the disabled message only after a correct password, D-06 return 404 for objects outside the user's scope.

## Requirements

- **S-2** Document Processor grants `Documents.Upload` and `Documents.Classify`. Processing Supervisor grants `Documents.Classify`. Tenant Admin grants both. Upload and classification override use these policies. The legacy review endpoints use `Review.Read` and `Review.Work`. No `[Authorize(Roles = …)]` remains.
- **S-4** `IScopeResolver` works out the schema scope of each permission from the role assignments. A global role, or a role set to "Allow All", covers all schemas. `SessionUserDto.permissionScopes` returns the result.
- **S-5** Document lists (inbox, repository, recent) and document details show only documents whose schema any of the caller's roles covers; a document that is not yet classified has no schema and stays visible. The legacy review endpoints (`/documents/{id}/review/*`) check `Review.Read` / `Review.Work` scope on the document's schema. The review queue and stats show only items in the user's `Review.Read` scope. Lock, save, approve and reject need `Review.Work` scope. Assign and reassign need `Review.Assign` scope, and the assignee needs `Review.Work` scope for the schema (otherwise 400). A review outside the user's scope returns 404.
- **S-9** Users, sessions and admin audit events are saved in the database when `Database:Provider` is PostgreSql or SqlServer, and stay in memory when it is InMemory. The bootstrap admin is created only when no user exists.
- **S-11** A disabled user who signs in with the correct password gets "Your account has been disabled. Please contact your administrator." Every other login failure keeps the generic M16 message.

## Design

- Scope travels with the request as `schema_scope` claims (`{permission}|*`, `{permission}|{packageId}`, or `{permission}|` for none). `SessionAuthenticationHandler` rebuilds them from the stored roles on every request, so role changes apply on the next call.
- A principal with no scope claims (the development placeholder sign-in, background work) is not schema-limited.
- Role assignments store schema package ids. Reviews and documents store the schema name. `SchemaScopeResolver` maps ids to names (case-insensitive). An item with no schema is covered only by "all schemas", except unclassified documents (see S-5).
- Checks run in the application layer: `ReviewScopeBehavior` and `DocumentScopeBehavior` (MediatR pipeline) cover single-object requests, and the queue, stats and document list handlers filter through `ICallerSchemaScope`. A review outside scope is `ReviewNotFoundException` (404 problem details). A document outside scope is `OutOfScopeException`, which `GlobalExceptionMiddleware` maps to 404.

## Monitor, Analytics and Exports (FR-011.4)

- `ScopedMonitoringReadStore` wraps the monitoring store for the Monitor and Analytics handlers. A caller with `Analytics.Read` uses that permission's scope. A caller without it (the Home summary and pipeline need only sign-in) uses the union of all their scopes. Row results are filtered by schema; the received, sources and pending-export counts take a schema filter that both stores apply (in SQL for the database). The Monitor overview lists only covered schemas. Documents not yet classified are always counted.
- The Exports list, details, history, attempts and document export status use the `Review.Read` scope. An export of an out-of-scope document is 404.

## Limits of the scope check

- Checked: document lists, every `/documents/{id}` route, reprocess and delete (also in groups), job progress, the legacy review API, every `/reviews/{id}` call, both document dashboards, queue, stats, exports, monitoring.
- Not limited: `/exports/monitoring`. It counts the deliveries of all schemas; it names no document.
- A new request with a document id must implement `IDocumentScopedRequest`, one with a review id `IReviewScopedRequest`; `SecurityRulesTests` fails otherwise. `DocumentReprocessService`, `DocumentDeleteService`, `DocumentDataExport` and the job progress handler check it with `DocumentScope.AllowsAsync`.
- `ViewerContextResolver` still tests role names, one of which does not exist (SG-14), against the rule above.
- Sessions, users and passwords: SV-AUTH.

| Role | Permissions |
|---|---|
| Tenant Administrator | all |
| Schema Designer | `Schema.Read`, `Schema.Manage`, `Integrations.Read`, `Integrations.Manage`, `Analytics.Read` |
| Document Processor | `Documents.Upload`, `Documents.Classify` |
| Manual Review Operator | `Review.Read`, `Review.Work` |
| Processing Supervisor | `Review.Read`, `Review.Work`, `Review.Assign`, `Review.Audit.Read`, `Review.Override`, `Analytics.Read`, `Documents.Classify` |

`Review.Manage` and `Review.ForceUnlock` belong to the administrator only.

## Not done in 273473 (follow-up)

- S-3, S-6, S-7, S-8 and S-10, as agreed with the user. S-1 is done since: a fallback policy requires sign-in and integration changes need `Integrations.Manage`, and reading sources and destinations needs `Integrations.Read`.

# Implementation Log

| Task | Scope | Notes |
|---|---|---|
| 273473 | S-2, S-4, S-5 (reviews, legacy review, documents, monitor, analytics, exports), S-9, S-11 | Document permissions added to the role map and policies; no `Authorize(Roles=…)` remains. `permissionScopes` added to the session. Scope enforced through pipeline behaviors and queue/stats/document-list filters. Identity stores are in the database when a database provider is set. A disabled user sees the disabled message only after a correct password. |
| 273473 | S-9 migration, monitor/analytics/exports scope | Migration `AddIdentityTables` (PostgreSql and SqlServer) creates `bold_users`, `bold_auth_sessions` and `bold_admin_audit_events`. The development placeholder sign-in also issues the document permissions. |
| SPEC-REVIEW | 2026-12-23, docs only | Role table, limits of the scope check and state of S-1 added from the code at 6f0fd84. Tests NOT RUN. |
| T-007 | S-5 completed for documents by id | 2026-12-31: every `/documents/{id}` route, group calls and job progress check the schema (SG-06). Limits of the scope check updated. |
| T-008 | S-5 completed for the dashboards and the review value check | 2026-12-31: `/dashboard`, `/documents/dashboard-summary` (SG-32) and `POST /reviews/{id}/validate` (SG-29) respect the schemas of the caller. |
