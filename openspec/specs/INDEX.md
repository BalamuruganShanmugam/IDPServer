# Specification Index

The one entry point to specs. Open one leaf per task: pick the one `Citable specs` row whose Scope covers the work, and update that file in place. Never copy a task spec into `openspec/specs/`. When no row fits, create a new leaf from `.agent/templates/spec.md` and add its row here, both only after the person confirms.

Not sure which row fits: `openspec/architecture/Server-Code-Map.md` maps folders and symptoms to specs. Before fixing a defect, check `openspec/architecture/Server-Known-Gaps.md`. In leaves with a "Current Implementation" section, that section wins over older text in the same file.

The Context Gate SPEC step accepts only a `Citable specs` path, and `harness.py verify` fails when a `spec.md` under `openspec/specs/` is not listed in one of these tables. A `Not specs` path that ends in `/` covers that whole folder.

## With every bug fix

Part of the fix, done without asking (policy: `.agent/policies/spec-sync.md`). Review the documentation even when the fix is small.

1. Linked leaf: compare the sections about the changed behaviour with the code after the fix. Correct what is wrong or outdated, add what is missing (rule, validation, error, permission, edge case), and add an Implementation Log row.
2. `openspec/architecture/Server-Known-Gaps.md`: delete the row when the fix closes a SG gap, and remove mentions of that id in the leaf. Add a row for a defect found but not fixed.
3. When affected, in `openspec/`: `Server-Api-Map.md` (routes, permissions), `Server-Code-Map.md` (new or moved folders).
4. Another leaf is affected: `task.py done` accepts changes to the linked `spec.md` only. Name the other leaf and what is wrong in the summary, and add a follow-up task.
5. A request, response, status or permission changed: check the counterpart in `bold-idp`. Its leaf and gap register are updated in that repository's own task.
6. No leaf covers the code: ask the person before creating one.
7. Describe only what the code does. State tests that did not run as NOT RUN.
8. Say in the summary which documents changed, or that they were reviewed and already correct.

## Citable specs

| Domain | Spec id | Path | Scope | Repository |
|---|---|---|---|---|
| ai-sdk-integration | ST-AI-SDK | `openspec/specs/ai-sdk-integration/spec.md` | Replace duplicate AI provider, masking and structured-output code with the Syncfusion AI SDK, no behaviour change | server |
| audit-history | S-HIST | `openspec/specs/audit-history/spec.md` | Canonical document history (`DocumentContext.AuditTrail` + Review audit) via `GET /api/v1/documents/{id}/history`, `HistoryEventTypes`, backfill | server |
| database-backed-repositories | ST-002 | `openspec/specs/database-backed-repositories/spec.md` | Database-backed repositories (EF Core, SQL Server / PostgreSQL, no in-memory entity store) | server |
| default-tenant | ST-001 | `openspec/specs/default-tenant/spec.md` | Default tenant foundation (`DefaultTenant.Id`, `ITenantProvider`, `TenantGuard.EnsureTenant`) until SDK-015 | server |
| extraction-confidence | ST-EXTCONF | `openspec/specs/extraction-confidence/spec.md` | Extraction confidence of schema-matched fields (`SchemaFieldMatcher.Score`: engine score times label match quality) | server |
| ai | SV-AI | `openspec/specs/ai/ai-assist/spec.md` | AI connection settings, classification, extraction, masking, usage (AS-BUILT, approval pending) | server |
| audit-history | S-HIST | `openspec/specs/audit-history/spec.md` | Canonical document history (`DocumentContext.AuditTrail` + Review audit) via `GET /api/v1/documents/{id}/history`, `HistoryEventTypes`, backfill | server |
| database-backed-repositories | ST-002 | `openspec/specs/database-backed-repositories/spec.md` | Database-backed repositories (EF Core, SQL Server / PostgreSQL, no in-memory entity store) | server |
| default-tenant | ST-001 | `openspec/specs/default-tenant/spec.md` | Default tenant foundation (`DefaultTenant.Id`, `ITenantProvider`, `TenantGuard.EnsureTenant`) until SDK-015 | server |
| documents | SV-DOCUMENTS | `openspec/specs/documents/document-api/spec.md` | Document lifecycle, upload, lists, reads, override, reprocess, delete, data export (AS-BUILT, approval pending) | server |
| documents | SV-PIPELINE | `openspec/specs/documents/processing-pipeline/spec.md` | Job processing, OCR, extraction, classification, schema matching, auto approval (AS-BUILT, approval pending) | server |
| harness | HARNESS | `openspec/specs/harness/spec.md` | Delivery harness for the server: inner and outer gates, Context Gate, spec navigation, control-plane verify, task loop and done rules | server |
| identity | SV-AUTH | `openspec/specs/identity/authentication/spec.md` | Sign-in, sessions, users, invitations, password reset, admin audit (AS-BUILT, approval pending) | server |
| identity | S-MR | `openspec/specs/identity/spec.md` | Multi-role access: effective permissions and schema scopes as the union of a user's roles; permission checks, never role names. Client counterpart in bold-idp | server |
| integrations | S-009 | `openspec/specs/integrations/spec.md` | Integrations as a whole: requirements and what is built | server |
| integrations | SV-EXPORT | `openspec/specs/integrations/exports-and-destinations/spec.md` | Export jobs, delivery, retry, destinations, environment variables (AS-BUILT, approval pending) | server |
| integrations | S-009C | `openspec/specs/integrations/S-009C/spec.md` | Email sources connector (Microsoft 365, Gmail, IMAP, polling, attachment intake). Client counterpart in bold-idp | server |
| integrations | S-009D | `openspec/specs/integrations/S-009D/spec.md` | Watched folders connector (allowed roots, file stability, polling, intake). Client counterpart in bold-idp | server |
| integrations | S-009E | `openspec/specs/integrations/S-009E/spec.md` | REST API sources connector (API key, HMAC signing, intake). Client counterpart in bold-idp | server |
| integrations | S-009F | `openspec/specs/integrations/S-009F/spec.md` | SFTP source connector: sources, polling, stable-file intake into processing, activity. Client counterpart in bold-idp | server |
| monitoring-analytics | ST-011 | `openspec/specs/monitoring-analytics/spec.md` | Home, Monitor and Analytics APIs: summary, timeseries, corrections, sources, pipeline, overview, errors with CSV, `Analytics.Read`. Client counterpart S-011 in bold-idp | server |
| platform | SV-FOUNDATION | `openspec/specs/platform/server-foundation/spec.md` | Start-up, authentication schemes, errors, tenants, persistence, workers, storage, configuration (AS-BUILT, approval pending) | server |
| platform | SV-HOSTING | `openspec/specs/platform/hosting-library/spec.md` | Bold IDP as a .NET library: the `BoldIdp.Hosting` package, two login ways, the web layer in `BoldIdp.Server` (APPROVED; built, tested on Windows, guide and sample ready; not released) | server |
| repository-investigation | S-002R | `openspec/specs/repository-investigation/spec.md` | Repository document investigation workspace (`DocumentsController` download, details, bounding boxes, history, CSV/JSON export) | server |
| review-experience | SV-REVIEW | `openspec/specs/review-experience/reviews/spec.md` | Review aggregate, queue, lock, draft, approve, reject, assignment, review audit (AS-BUILT, approval pending) | server |
| schema-management | SV-SCHEMA | `openspec/specs/schema-management/schema-packages/spec.md` | Schema packages: storage, saving, change effects, rules, import, export (AS-BUILT, approval pending) | server |
| schema-selection | ST-SCHSEL | `openspec/specs/schema-selection/spec.md` | How the rules choose a document's schema: score, close results, and when review may be skipped | server |

## Not citable

| Path | Reason | Use instead |
|---|---|---|

## Not specs

| Path | What it is |
|---|---|
| `openspec/specs/prompt/` | AI prompts |
| `openspec/specs/integration/` | S-009A v1 and v2 architecture/export framework reference documents (canonical v2: `S-009A-Integration-Runtime-Export-Framework-v2.md`) |
| `openspec/specs/integrations/S-011-Destinations-and-Environment-Variables-Spec.md` | Supporting document for S-011 destinations and environment variables (not a leaf spec) |
| `openspec/specs/identity/S-010-IMPL/` | S-010 implementation parts (supporting material) |
| `openspec/specs/integrations/565804-EmailFolderImplementationdocs/` | S-009C/S-009D implementation parts (supporting material) |
| `openspec/.reference/` | Copied demo code |
| `openspec/architecture/Server-Code-Map.md` | Source folder and symptom to spec |
| `openspec/architecture/Server-Known-Gaps.md` | Defects and gaps found in the server code (SG ids) |
| `openspec/architecture/Server-Api-Map.md` | Every route with its permission |
| `openspec/architecture/review-experience/` | S-004R design document |
| `openspec/S005R-document-classification-lifecycle-foundation/` | Original plan for classification, schema packages and lifecycle |
