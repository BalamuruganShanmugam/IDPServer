# Specification Index

The one entry point to specs. Open one leaf per task: pick the one `Citable specs` row whose Scope covers the work, and update that file in place. Never copy a task spec into `openspec/specs/`. When no row fits, create a new leaf from `.agent/templates/spec.md` and add its row here, both only after the person confirms.

The Context Gate SPEC step accepts only a `Citable specs` path, and `harness.py verify` fails when a `spec.md` under `openspec/specs/` is not listed in one of these tables. A `Not specs` path that ends in `/` covers that whole folder.

## Citable specs

| Domain | Spec id | Path | Scope | Repository |
|---|---|---|---|---|
| audit-history | S-HIST | `openspec/specs/audit-history/spec.md` | Canonical document history (`DocumentContext.AuditTrail` + Review audit) via `GET /api/v1/documents/{id}/history`, `HistoryEventTypes`, backfill | server |
| database-backed-repositories | ST-002 | `openspec/specs/database-backed-repositories/spec.md` | Database-backed repositories (EF Core, SQL Server / PostgreSQL, no in-memory entity store) | server |
| default-tenant | ST-001 | `openspec/specs/default-tenant/spec.md` | Default tenant foundation (`DefaultTenant.Id`, `ITenantProvider`, `TenantGuard.EnsureTenant`) until SDK-015 | server |
| harness | HARNESS | `openspec/specs/harness/spec.md` | Delivery harness for the server: inner and outer gates, Context Gate, spec navigation, control-plane verify, task loop and done rules | server |
| identity | S-MR | `openspec/specs/identity/spec.md` | Multi-role access: effective permissions and schema scopes as the union of a user's roles; permission checks, never role names. Client counterpart in bold-idp | server |
| integrations | S-009 | `openspec/specs/integrations/spec.md` | Integrations framework (source/destination connectors, connection lifecycle, architecture rules) | server |
| integrations | S-009C | `openspec/specs/integrations/S-009C/spec.md` | Email sources connector (Microsoft 365, Gmail, polling, attachment intake). Client counterpart in bold-idp | server |
| integrations | S-009D | `openspec/specs/integrations/S-009D/spec.md` | Watched folders connector (allowed roots, file stability, polling, intake). Client counterpart in bold-idp | server |
| integrations | S-009E | `openspec/specs/integrations/S-009E/spec.md` | REST API sources connector (API key, HMAC signing, intake). Client counterpart in bold-idp | server |
| integrations | S-009F | `openspec/specs/integrations/S-009F/spec.md` | SFTP source connector: sources, polling, stable-file intake into processing, activity. Client counterpart in bold-idp | server |
| monitoring-analytics | ST-011 | `openspec/specs/monitoring-analytics/spec.md` | Home, Monitor and Analytics APIs: summary, timeseries, corrections, sources, pipeline, overview, errors with CSV, `Analytics.Read`. Client counterpart S-011 in bold-idp | server |
| repository-investigation | S-002R | `openspec/specs/repository-investigation/spec.md` | Repository document investigation workspace (`DocumentsController` download, details, bounding boxes, history, CSV/JSON export) | server |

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
