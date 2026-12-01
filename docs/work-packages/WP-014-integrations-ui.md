# WP-014 Integrations UI

## 1. Purpose

Replace the `UnderDevelopment` placeholder on the `/integrations` route with the working Integrations administration screen, matching the reference design and the requirements in REQ-INTEGRATIONS-001 Section 9.

The visual reference already exists in the client at `src/modules/integrations/pages/IntegrationsPreview.tsx` — the same four tabs, card grid and status pills as the supplied reference UI. This work package turns that mock into a data-backed screen.

## 2. Requirements

Implements:

- `docs/requirements/Integrations-Requirements.md` — Section 9
- `openspec/specs/integrations/spec.md` — none directly; consumes the WP-012 API contract
- `bold-idp` repo → `openspec/uiux/Screen-Catalog.md` — SCR-013 Integrations
- `bold-idp` repo → `openspec/uiux/UI-Standards.md`

Depends on:

- `docs/work-packages/WP-012-integration-framework.md` (API contract)
- `docs/work-packages/WP-013-integration-connectors.md` (catalog entries and connector metadata)

## 3. Scope

### In Scope

- Feature slice `src/features/integrations/` with `api/`, `queries/`, `models/`, `pages/`, `components/`, `types/` — the new data-backed page lives here
- `src/modules/integrations/pages/IntegrationsPage.tsx` becomes a thin re-export of the feature page, replacing the `UnderDevelopment` placeholder it currently renders
- Four tabs: Sources, Destinations, API clients, Environment variables
- Source and destination connection dialogs driven by the server-provided configuration schema
- Test-connection, sync-now, enable/disable, delete and retry actions
- Batch upload panel and mobile upload link panel
- Delivery-attempt table with per-row retry
- API client creation and secret rotation with one-time secret display
- Environment variable creation, rotation and deletion with masked values
- Bearer authorization added to the shared API client

### Out of Scope

- Server-side changes (WP-012 / WP-013)
- Connector marketplace browsing beyond the server-provided catalog
- Dashboarding of connector health trends (a separate screen under SCR-014 Monitor)

## 4. Screen Specification

### 4.1 Page chrome

```
Title:     Integrations
Subtitle:  Connect where documents come from and where results go.
Tabs:      Sources | Destinations | API clients | Environment variables
```

Implemented with the existing `.ph` page-header block and the existing `.tabs` pattern (`role="tablist"`, `aria-selected`), matching `IntegrationsPreview.tsx`, `AdminPage.tsx` and `MonitorPreview.tsx`.

### 4.2 Sources tab

| Element | Specification |
|---|---|
| Card grid | `.grid c3`, one `.card` per configured source |
| Card title | Connector display name |
| Card detail | Connector-specific identifier (site id, folder path, bucket, host) in `.note mono` |
| Status pill | `.pill p-ok` Active, `.pill p-warn` Degraded, `.pill p-bad` Error, `.pill p-n` Disabled |
| Card meta | Last sync time, last success |
| Actions | Test connection, Sync now, Edit, Enable/Disable, Delete |
| Toolbar | **+ Add source**, **Batch upload**, **Mobile upload link** |
| Empty state | "No sources configured. Add a source to begin ingesting documents." |
| Loading state | Skeleton cards while the query is in flight |
| Error state | Inline error with a Retry action; no raw server message leakage |

### 4.3 Destinations tab

| Element | Specification |
|---|---|
| Card grid | `.grid c3`, one `.card` per configured destination |
| Card title | Connector display name |
| Card detail | Target detail (URL, table, bucket, warehouse) in `.note mono` |
| Status pill | Same status mapping as Sources |
| Card meta | Delivered / failed / dead-lettered counters, last delivery time |
| Actions | Test connection, Edit, Enable/Disable, Delete, View deliveries |
| Toolbar | **+ Add destination** |
| Deliveries view | Table: document, status, attempt, response code, timestamp, error, **Retry** |

### 4.4 API clients tab

| Element | Specification |
|---|---|
| Table columns | Name, Client ID, Flow, Scopes, Token lifetime, Created, Status, Actions |
| Toolbar | **Create API client** |
| Create form | Name, flow (`ClientCredentials` / `AuthorizationCode`), scopes, token lifetime |
| Secret display | Shown once after creation or rotation in a copyable panel with an explicit "this cannot be retrieved again" notice and an acknowledgement action |
| Actions | Edit, Rotate secret, Revoke |

### 4.5 Environment variables tab

| Element | Specification |
|---|---|
| Table columns | Name, Type, Value (masked `••••••••`), Description, Updated, Actions |
| Toolbar | **Create variable**, note "Secrets are encrypted. Saved values cannot be read back." |
| Create form | Name, type (`secret`), value, description |
| Actions | Edit (rotate), Delete |
| Delete guard | Blocked when a connector references the variable; the message names the referencing connectors |
| Value display | Never rendered after submission — only the masked fingerprint returned by the server |

## 5. API Client Changes

| File | Change |
|---|---|
| `src/services/apiRoutes.ts` | Add a lower-camelCase `integrations` endpoint group under the existing `/api/v1` prefix, matching the file's existing group naming |
| `src/services/apiClient.ts` | Add bearer authorization to `requestJson` and `requestMultipart` — the shared client currently sends no `Authorization` header |
| `src/features/integrations/api/integrationsApi.ts` | One typed function per endpoint |
| `src/features/integrations/queries/*.queries.ts` | TanStack Query hooks with a query-key factory |
| `src/features/integrations/models/` | Response and request models mirroring the server contracts |
| `src/features/integrations/components/` | `SourceCard`, `DestinationCard`, `ConnectionDialog`, `DeliveryTable`, `ApiClientTable`, `EnvironmentVariableTable`, `SecretRevealPanel` |
| `src/features/integrations/pages/IntegrationsPage.tsx` | The four-tab page |
| `src/modules/integrations/pages/IntegrationsPage.tsx` | Re-export the feature page, replacing the placeholder |

## 6. UI Standards Compliance

| ID | Requirement | Verification |
|---|---|---|
| UI-01 | Use the `.tabs` pattern, not raw Syncfusion `TabComponent` | Code review + component test |
| UI-02 | Use `.card`, `.grid` + `.c3` (two sibling classes), `.pill p-*` from `src/styles/reference.css` | Visual review |
| UI-03 | Use the existing design tokens; no new hard-coded colours | Grep the diff for hex literals |
| UI-04 | Use Syncfusion EJ2 only where no Bold IDP wrapper exists | `bold-idp` repo → `openspec/uiux/Syncfusion-Wrappers.md` review |
| UI-05 | Use the shared fetch helpers, with bearer authorization added | Unit test on the client |
| UI-06 | TanStack Query for server state with query-key factories | Code review |
| UI-07 | Never render a secret after submission | Unit test asserting the value is absent from the DOM |
| UI-08 | Dark mode supported through the token overrides | Visual review in dark theme |
| UI-09 | Destructive actions require a named confirmation | Component test |
| UI-10 | Responsive to 1024 px with no horizontal grid scrolling | Visual review |

## 7. Acceptance Criteria

- [ ] The `/integrations` route renders the four tabs and no longer shows `UnderDevelopment`
- [ ] The Sources tab lists configured sources with status pills and supports test, sync, edit, enable/disable and delete
- [ ] The Destinations tab lists configured destinations with counters and supports viewing and retrying delivery attempts
- [ ] The API clients tab creates, lists, rotates and revokes clients, showing the secret exactly once
- [ ] The Environment variables tab creates, lists, rotates and deletes variables, showing masked values only
- [ ] A connector type can be added to the server catalog and appear in the picker with no client code change
- [ ] A secret value is absent from the DOM after the reveal panel is dismissed
- [ ] All list queries invalidate on mutation
- [ ] The page renders correctly in light and dark themes
- [ ] The existing client test suite stays green

## 8. Testing Plan

| Suite | Coverage |
|---|---|
| `src/features/integrations/**/*.test.tsx` *(to be created)* | Tab rendering, card fields, status-pill mapping, confirmation dialogs, one-time secret reveal, masked value rendering |
| `src/features/integrations/api/integrationsApi.test.ts` *(to be created)* | Request shape, bearer header, error mapping |
| `src/services/apiClient.test.ts` *(to be created — the file does not exist today)* | Authorization header is attached |
| MSW handlers | Canned responses for every endpoint used by the screen |

Naming follows the existing Vitest convention in the client. All three test files are **new** — none exists in the client repository today.

## 9. Dependencies

| Dependency | Reason |
|---|---|
| WP-012 Integration Framework | The API contract this screen consumes |
| WP-013 Integration Connectors | Connector metadata shown in the catalog picker |

The screen must compile and render its empty, loading and error states before WP-013 lands, so the two work packages can proceed in parallel.

## 10. Risks

| ID | Risk | Mitigation |
|---|---|---|
| WP14-R1 | The shared API client omits the `Authorization` header | Add it in this work package with a unit test; check for callers that rely on its absence |
| WP14-R2 | Dynamic connector forms produce inconsistent field types | Drive the form from the server-provided configuration schema, not from a hard-coded per-connector map |
| WP14-R3 | Secret material reaches the DOM or a log | Render the secret once, clear it on dismiss, and never log the response body |

## 11. Log

| Date | Change | Author |
|---|---|---|
| 2026-11-05 | Initial work package authored from REQ-INTEGRATIONS-001 | Bold Create Agent |
