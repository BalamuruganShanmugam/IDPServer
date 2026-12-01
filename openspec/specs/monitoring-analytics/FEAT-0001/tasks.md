# FEAT-0001 Tasks

Base branch: `DBProvider` in both repositories. The work branch is `bc/4f9e0a1a`, and the pull requests target `DBProvider`.
ADO work item `IDP-0010`: commits `IDP-0010: <summary>`, pull request titles `Feature(IDP-0010): <summary>`.

- [x] 1. Run the Context Gate in both repositories and write the leaf-v3 specs
  - `harness.py context start feature --task FEAT-0001` in `bold-idp-server` and `bold-idp`. Pass ORIENT, ROUTE and REQUIREMENT, and confirm SCOPE with the user.
  - Create `bold-idp-server/openspec/specs/monitoring-analytics/spec.md` and `bold-idp/openspec/specs/operate/S-011/spec.md` (leaf-v3) from this spec, and add the client `INDEX.md` row.
  - Confirm against the `DBProvider` code: the `current_stage` / `ProcessingStage` to UI stage mapping, whether `bold_documents` stores the intake source, and the `RolePermissionMap` / `ReviewPermissions` pattern.
  - _Requirements: R1–R11_

- [x] 2. Server: metric definitions and stage mapping (test first)
  - Unit tests, then `MetricDefinitions` (classifier accuracy, field accuracy, documents without corrections, denominator 0 giving `null`), the stage mapping, the stuck-queue rule with `Monitoring:*` options, and filling empty time buckets.
  - STP uses the interim definition "approved without corrections". Tests: a Completed document with no review counts, one with an approved uncorrected review counts, and corrected or rejected documents do not. Home, Monitor and Analytics all use this one definition.
  - Stuck-queue settings: defaults `Monitoring:StuckQueueThreshold` = 100 and `Monitoring:StuckWindowMinutes` = 10 in `appsettings.json`, per deployment. Test at 99, 100 and 101 documents and at 9 and 10 minutes.
  - Review-work estimate: the median review time (lock to decision) of approved reviews in the last 7 days, or 3 minutes with no history. Test both cases.
  - _Requirements: R1.3, R3.1, R6.2, R6.3, R9.3–R9.8_

- [x] 3. Server: intake source column and indexes (only if missing)
  - Add a nullable `source` column on `bold_documents`, set at web upload, API, email and watched-folder intake, with older rows reported as `Unknown`.
  - Add the `(tenant_id, status, current_stage)` and `(tenant_id, created_at)` indexes if the queries need them.
  - Write the EF migration for SQL Server and PostgreSQL following the `database-backed-repositories` migration rule. `PersistenceModelTests`, `StoredPayloadCompatibilityTests` (add the stored name) and the unit tests for the source on each intake path must pass.
  - _Requirements: R10.3_

- [x] 4. Server: analytics queries and `AnalyticsController`
  - `summary`, `timeseries`, `corrections` and `sources` as read-only SQL aggregate queries (no change tracking, no full-table loads), the DTOs in `BoldIdp.Contracts`, and the controller under `/api/v1/analytics`.
  - Integration tests on the database provider: values against seeded data, isolation between two tenants, 422 for bad `range`, `metric` and `interval`.
  - _Requirements: R1.1–R1.3, R5, R6.5, R9, R10, R11.4_

- [x] 5. Server: monitor queries and `MonitorController`
  - `pipeline`, `overview` (health and `generatedAt`) and `errors` (search, filters, paging, `format=csv` with formula escaping, a 10,000-row cap and the `X-Truncated` header).
  - Integration tests for each, including tenant isolation and CSV escaping and truncation.
  - _Requirements: R3, R6.1–R6.4, R8, R11.4_

- [x] 6. Server: documents list filters and `Analytics.Read` permission
  - Add the optional `stage`, `schema`, `from` and `to` filters to `GET /documents` in SQL, and regression-test that existing calls are unchanged.
  - Add `AnalyticsPermissions.Read` and its policy, granted in `RolePermissionMap` to TenantAdmin, SchemaDesigner and ProcessingSupervisor, on both controllers. Unit test the map, a 403 test per denied role, and a 404 test for a cross-tenant history ID.
  - _Requirements: R7.1, R7.2, R11.3, R11.4_

- [x] 7. Server: gates and spec sync
  - `dotnet build` and `dotnet test BoldIdp.Server.sln`, plus `harness.py gate run --lane inner`. Update the server openspec (out-of-scope line, API summary) and add the Implementation Log row.
  - _Requirements: R1–R11 (server side)_

- [x] 8. Client: services, hooks and contracts
  - `analytics.service.ts` and `monitor.service.ts`, and the React Query hooks (30 s refetch for Monitor overview). Update Api-Integration-Map and Api-Mock-Contract-List (`analytics/trends` becomes `analytics/timeseries`), and write the service unit tests.
  - _Requirements: R1, R3, R5, R6.6, R8, R9, R10_

- [x] 9. Client: section access
  - In `src/app/access/roleAccess.ts`, remove `DocumentProcessor` from the `monitor` case (confirmed by the user). Keep `analytics` as it is. The existing `SectionGuard` hides the nav item and shows the access-denied page.
  - Update the role tests for both sections: Document Processor and Manual Review Operator are denied both, and the other three roles are allowed both.
  - _Requirements: R11.1, R11.2, R11.5_

- [x] 10. Client: Home page
  - `KpiCard` (deltas, skeletons, per-card error with Retry), `UploadDropZone` (existing upload service, validation messages, keyboard activation, refresh after upload), `PipelineTracker` (role-aware links), `AttentionList` (review and failed items, "All clear.") and `DocumentsPerDayChart`, in the existing `src/modules/dashboard/pages/DashboardPage.tsx`.
  - Show the STP tooltip "Completed with no corrections".
  - Component tests for each state.
  - _Requirements: R1, R2, R3, R4, R5, R9.8_

- [x] 11. Client: Monitor page
  - In `src/modules/monitor/pages/MonitorPage.tsx`, the Overview tab (Grid, Health pill, row click to Transactions, 3 charts, last updated), the Transactions tab (filters in the URL, event-log dialog, Open for review, empty state) and the Errors tab (search, filters, CSV download, truncation notice).
  - Component tests.
  - _Requirements: R6, R7, R8_

- [x] 12. Client: Analytics page
  - In `src/modules/analytics/pages/AnalyticsPage.tsx`: range chips, the 4 KPI cards with the "—" no-data state, the STP line chart, the most-corrected-fields bar chart with colour thresholds, the documents-by-source donut, and empty states.
  - Component tests, including the range switch.
  - _Requirements: R9, R10_

- [x] 13. Client: gates, spec sync and end-to-end check
  - Run `harness.py gate run --lane inner` (typecheck, eslint, build, tests, coverage-diff). Update the S-011 spec with an Implementation Log row.
  - Run the client against the server locally on a database provider, and check each screen against the reference design for two tenants and two roles.
  - _Requirements: R1–R11_
