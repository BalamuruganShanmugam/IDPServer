# FEAT-0001 Prepare spec for Home, Monitor, Analysis

## Goal

"Prepare spec for Home, Monitor, Analysis", using the attached reference design (`Bold IDP.html`) and the PRD, REST API Plan and System Design documents for the Home, Monitor and Analytics ("Analysis") tabs.

Today the client has the three routes (`/dashboard`, `/monitor`, `/analytics`), but Home shows only basic counters and the server has no monitoring or analytics APIs ("Analytics, monitoring" is listed as out of scope in `IDP_Specification_Server.MD`). This feature builds the three screens from the reference design in the client (`bold-idp`). It also adds the server APIs (`bold-idp-server`) that calculate every metric from real stored data: documents, processing stages, reviews and field corrections.

User stories:
- As any signed-in user, I want a **Home** page that shows what needs me today (KPIs, the pipeline right now, my review and failed items, an upload drop zone), so that I can start work in one click.
- As a Processing Supervisor or Tenant Administrator, I want a **Monitor** page with live health per schema, a transaction list and an error log, so that I can see why work is stuck and act on it.
- As a Schema Designer, Tenant Administrator or business owner, I want an **Analytics** page that shows how well automation works and which fields people still correct, so that I can tune schemas and trust the numbers.

## Requirements

### R1 Home: KPI cards
From the request: "check the Home … tabs requirements" (reference design Home: "Documents today", "Straight-through rate", "Waiting for review", "Average time to complete"; PRD FR-PRC-01, G2).
1. WHEN a user opens Home THE SYSTEM SHALL show four KPI cards: Documents today, Straight-through rate (last 7 days), Waiting for review, and Average time to complete (last 7 days).
2. WHEN the KPI values load THE SYSTEM SHALL show each card's change against the previous period: "vs yesterday" for Documents today, "this week" in points for STP rate, and seconds faster or slower for Average time to complete. An improvement is shown in the success colour and a decline in the error colour.
3. WHEN Waiting for review is shown THE SYSTEM SHALL show the estimated review work as "About N min of work", where N = documents waiting × the median review time of approved reviews in the last 7 days (3 minutes per document when no review history exists).
4. WHILE the KPI request is pending THE SYSTEM SHALL show skeleton cards, and IF the request fails THEN THE SYSTEM SHALL show an inline error with a Retry action without hiding the rest of the page.

### R2 Home: upload drop zone
From the request: "check the Home … tabs requirements" (reference design: "Drop documents here or click to upload"; PRD FR-ING-01).
1. WHEN a user drops files on the Home drop zone, or clicks it and picks files, THE SYSTEM SHALL upload them through the existing upload service with the same validation as the Upload page (type, non-empty, size).
2. IF a file fails client-side validation THEN THE SYSTEM SHALL show which file was refused and why, and SHALL NOT send it.
3. WHEN an upload succeeds THE SYSTEM SHALL show a confirmation and refresh the Home KPIs, pipeline and attention list.
4. THE SYSTEM SHALL list in the drop zone only the formats the Upload page currently accepts (PDF, JPG, PNG today; DOCX and TIFF stay hidden until verified, as in `IDP_Specification_Client.MD` §5).
5. WHEN the drop zone has keyboard focus and the user presses Enter or Space THE SYSTEM SHALL open the file picker.

### R3 Home: pipeline right now
From the request: "check the Home … tabs requirements" (reference design "Pipeline right now"; PRD FR-PRC-01 "Stage status is visible on Home and Monitor"; REST plan `GET /v1/monitor/pipeline`).
1. WHEN a user opens Home THE SYSTEM SHALL show the count of the tenant's documents currently in each pipeline stage, in order: Ingest, Classify, Extract, Validate, Review, Export.
2. WHEN the user selects the Review stage THE SYSTEM SHALL open the Review queue, and WHEN the user selects any other stage THE SYSTEM SHALL open Monitor > Transactions filtered by that stage, if the user's role can open Monitor.
3. IF the user's role cannot open Monitor THEN THE SYSTEM SHALL show the stage counts as non-interactive.

### R4 Home: needs your attention
From the request: "check the Home … tabs requirements" (reference design "Needs your attention").
1. WHEN a user opens Home THE SYSTEM SHALL list the most recent documents that need review (up to 10), each with file name, document type, source, received time, confidence and a Review button.
2. WHEN the user selects Review on an item THE SYSTEM SHALL open that document's review workspace.
3. WHEN failed documents exist THE SYSTEM SHALL list them below the review items (up to 10), each with file name, failure reason and a View button that opens the document's detail page.
4. IF there are no review or failed items THEN THE SYSTEM SHALL show "All clear."
5. IF the user's role cannot open Review THEN THE SYSTEM SHALL hide the Review buttons and keep the list read-only.

### R5 Home: documents per day
From the request: "check the Home … tabs requirements" (reference design "Documents per day").
1. WHEN a user opens Home THE SYSTEM SHALL show a line chart of documents received per day for the last 7 days, including today, labelled by weekday in the tenant's time zone (UTC when none is set).
2. IF there is no data for a day THEN THE SYSTEM SHALL plot 0 for that day.

### R6 Monitor: overview per schema
From the request: "check the … Moniter … tabs requirements" (reference design Monitor > Overview; PRD FR-MON-01, FR-MON-02; REST plan `GET /v1/monitor/overview`).
1. WHEN an authorised user opens Monitor THE SYSTEM SHALL show the Overview tab by default with one row per enabled schema: Schema, Type (Process or Classification), Queue / throughput per hour, STP rate, Accuracy and Health.
2. THE SYSTEM SHALL calculate Queue as the schema's documents that are received or processing and not yet in review or finished, and throughput per hour as the documents that left processing in the last 60 minutes.
3. IF a schema's queue is at or above the stuck threshold (default 100) and its throughput is 0 for the stuck window (default 10 minutes) THEN THE SYSTEM SHALL flag the row "Stuck, investigate". Otherwise THE SYSTEM SHALL show "Healthy".
4. WHEN the user selects a schema row THE SYSTEM SHALL open the Transactions tab filtered by that schema.
5. WHEN the Overview tab is open THE SYSTEM SHALL show three charts for the last 6 hours in hourly points: Throughput, Queue and Average duration (seconds).
6. WHILE the Monitor page is open THE SYSTEM SHALL refresh the Overview data every 30 seconds, and SHALL show the time it was last updated.

### R7 Monitor: transactions
From the request: "check the … Moniter … tabs requirements" (reference design Monitor > Transactions; PRD FR-MON-03, FR-MON-04 "open for review").
1. WHEN the user opens the Transactions tab THE SYSTEM SHALL show a paged list of the tenant's documents with Transaction (file name), ID, Schema, Stage, Status and received time, newest first.
2. WHEN the user sets the Schema, Stage, Status or Period (last hour, 24 hours, 7 days, 30 days) filter THE SYSTEM SHALL reload the list with only matching documents, and SHALL keep the filters in the URL.
3. WHEN the user selects a transaction name THE SYSTEM SHALL show its event log (time, level, event) from the document history.
4. WHEN a transaction needs review and the user's role can open Review THE SYSTEM SHALL show an "Open for review" action that opens its review workspace.
5. IF no documents match THEN THE SYSTEM SHALL show "No transactions match. Try a different filter."

### R8 Monitor: error log with CSV export
From the request: "check the … Moniter … tabs requirements" (reference design Monitor > Errors; PRD FR-MON-05).
1. WHEN the user opens the Errors tab THE SYSTEM SHALL list the tenant's processing errors and warnings with Date, Transaction ID, Event (Error or Warning), Schema, Step and Description, newest first.
2. WHEN the user types in the search box THE SYSTEM SHALL filter the list by transaction ID or description. WHEN the user sets the Event, Schema or Period filter THE SYSTEM SHALL filter the list by those values.
3. WHEN the user selects a transaction ID THE SYSTEM SHALL show that transaction's event log.
4. WHEN the user selects Export to CSV THE SYSTEM SHALL download a CSV of the currently filtered list, up to 10,000 rows. Each cell that starts with `=`, `+`, `-` or `@` is escaped to prevent formula injection.
5. IF the filtered list has more than 10,000 rows THEN THE SYSTEM SHALL export the newest 10,000 and tell the user the export was truncated.

### R9 Analytics: KPIs and range
From the request: "check the … Analysis tabs requirements" (reference design Analytics; PRD FR-MON-06, Section 10 metric definitions).
1. WHEN an authorised user opens Analytics THE SYSTEM SHALL show the range chips "Last 7 days" (default) and "Last 30 days", and four KPI cards: STP rate, Classifier accuracy, Field extraction accuracy and Documents without corrections.
2. WHEN the user changes the range THE SYSTEM SHALL recalculate every card and chart on the page for that range.
3. THE SYSTEM SHALL calculate STP rate as finished documents that reached Completed either with no review task or with a review approved with no modified field, divided by all finished documents (Completed or Rejected) in the range. This interim definition ("approved without corrections") is used while V1 reviews every document.
4. THE SYSTEM SHALL calculate Classifier accuracy as reviewed documents whose document type was not overridden, divided by all reviewed documents in the range.
5. THE SYSTEM SHALL calculate Field extraction accuracy as reviewed fields not modified by the reviewer, divided by all reviewed fields in approved reviews in the range.
6. THE SYSTEM SHALL calculate Documents without corrections as approved reviews with no modified field, divided by all approved reviews in the range.
7. IF a metric has no data in the range (denominator 0) THEN THE SYSTEM SHALL show "—" with the note "No data in this period" instead of 0%.
8. WHEN the STP rate is shown on Home, Monitor or Analytics THE SYSTEM SHALL use the same definition (R9.3) and show the tooltip "Completed with no corrections".

### R10 Analytics: charts
From the request: "check the … Analysis tabs requirements" (reference design "STP rate over time", "Most corrected fields", "Documents by source"; REST plan `/v1/analytics/timeseries`, `/corrections`, `/sources`).
1. WHEN Analytics loads THE SYSTEM SHALL show a line chart of the daily STP rate (%) for each day of the range.
2. WHEN Analytics loads THE SYSTEM SHALL show a bar chart of the 5 most corrected fields in the range, with the share of reviews that corrected each field. The bars use the error colour from 25% up, the warning colour from 10% to 25%, and the accent colour below 10%.
3. WHEN Analytics loads THE SYSTEM SHALL show a donut chart of documents by source (for example Web upload, API, Email, Folder, Mobile) in the range, with each source's share in a legend.
4. IF a chart has no data THEN THE SYSTEM SHALL show an empty state in place of the chart.

### R11 Access and tenant isolation
From the request: "check the Home, Moniter and Analysis tabs requirements" (reference design role matrix; REST plan scope `analytics:read`; PRD personas).
1. THE SYSTEM SHALL show Home to every signed-in role, and Monitor and Analytics only to Tenant Administrator, Schema Designer and Processing Supervisor.
2. IF a user without access opens `/monitor` or `/analytics` THEN THE SYSTEM SHALL hide the navigation item and show the access-denied page instead of the content.
3. IF a caller without the analytics read permission calls a Monitor or Analytics API THEN THE SYSTEM SHALL return 403 with a ProblemDetails body.
4. WHEN any Home, Monitor or Analytics API is called THE SYSTEM SHALL calculate the result only from the caller's tenant data, and SHALL return 404 for a transaction ID of another tenant.
5. IF the signed-in user's only roles are Document Processor or Manual Review Operator THEN THE SYSTEM SHALL hide Monitor and Analytics from the navigation and from the Home stage links (R3.3).

### Out of scope

- AI insights (Home) and "What AI recommends" (Analytics), PRD FR-MON-07 (Could): left out by your choice for this release.
- Cancel and Restart actions on Monitor transactions (FR-MON-04, except "open for review"): left out by your choice. Monitor stays read-only.
- Executive dashboard metrics from the HLR (cost savings, tenant utilisation) and SLA performance: these are not in the reference design for these tabs.
- Real-time push (SignalR or WebSocket): the pages poll, as S-009B does in V1.

## Design

### Overview

The server gets a new read-only **Monitoring and Analytics** module made of CQRS queries in `BoldIdp.Application`. Each query reads the existing document, history and review stores for the caller's tenant and calculates the metric. Nothing is written, except one small additive field where the source data does not exist yet: the document intake source. A thin `MonitorController` and `AnalyticsController` in `BoldIdp.Api` expose the queries under `/api/v1`, protected by one `Analytics.Read` policy. The transaction list reuses the existing documents list and history endpoints, with stage and period filters added, instead of a parallel `/transactions` API.

The client gets an `analytics.service.ts` / `monitor.service.ts` pair with React Query hooks. The Home page (`DashboardPage.tsx`) is rebuilt to the reference layout, and the Monitor and Analytics pages are built with Syncfusion Charts and Grid, following the existing feature structure and theme.

### Architecture

```mermaid
flowchart LR
  subgraph Client["bold-idp (React)"]
    H[Home /dashboard]
    M[Monitor /monitor<br/>Overview, Transactions, Errors]
    A[Analytics /analytics]
    S[analytics.service / monitor.service<br/>React Query hooks]
    U[existing upload.service]
    H --> S
    M --> S
    A --> S
    H --> U
  end
  subgraph Server["bold-idp-server (.NET 10)"]
    C1[MonitorController]
    C2[AnalyticsController]
    C3[DocumentsController<br/>list + history, existing]
    Q[Application queries<br/>MediatR, tenant-scoped]
    R[(Document, history,<br/>review stores)]
    C1 --> Q
    C2 --> Q
    C3 --> R
    Q --> R
  end
  S -- "GET /api/v1/monitor/*" --> C1
  S -- "GET /api/v1/analytics/*" --> C2
  S -- "GET /api/v1/documents?stage&schema&status&from&to" --> C3
  U -- "POST /api/v1/documents/upload" --> C3
```

Pipeline stage mapping from the existing `ProcessingStage` and `DocumentStatus` values. This is a proposal, to be confirmed against the code at the Context Gate:

| UI stage | Server state |
|---|---|
| Ingest | Status `Uploaded`, or stage `Registered` / `Queued` / `OCR*` |
| Classify | Stage `Classification*` |
| Extract | Stage `Extraction*` |
| Validate | Stage `ValidationRequired` |
| Review | Status `ReviewRequired` (review `NeedsReview` or `InReview`) |
| Export | Status `Completed` with an export not yet delivered (from the S-009A export state when present, otherwise 0) |

### Components and interfaces

**Server (`bold-idp-server`)**. Exact paths are confirmed at the Context Gate:

| Endpoint | Purpose | Requirements |
|---|---|---|
| `GET /api/v1/analytics/summary?range=7d\|30d` | `documentsToday`, `documentsYesterday`, `stpRate`, `stpRatePrevious`, `waitingForReview`, `estimatedReviewMinutes`, `averageTimeToCompleteSeconds` (+ previous), `classifierAccuracy`, `fieldAccuracy`, `documentsWithoutCorrections`; rates are 0-100 or `null` when there is no data | R1, R9 |
| `GET /api/v1/analytics/timeseries?metric=documents\|stp\|throughput\|queue\|duration&range=6h\|7d\|30d&interval=hour\|day` | `[{ "bucket": ISO time, "value": number }]`, every bucket present (0 when empty) | R5, R6.5, R10.1 |
| `GET /api/v1/analytics/corrections?range=&top=5` | `[{ fieldName, displayName, correctedCount, reviewCount, share }]` | R10.2 |
| `GET /api/v1/analytics/sources?range=` | `[{ source, count, share }]` | R10.3 |
| `GET /api/v1/monitor/pipeline` | `[{ stage, count }]` in fixed order | R3 |
| `GET /api/v1/monitor/overview` | `[{ schemaName, kind, queue, throughputPerHour, stpRate, accuracy, health: Healthy\|Stuck }]` + `generatedAt` | R6 |
| `GET /api/v1/monitor/errors?q=&level=&schema=&from=&to=&page=&pageSize=` and `format=csv` | Paged error and warning events from document history; CSV up to 10,000 rows, with an `X-Truncated: true` header when truncated | R8 |
| `GET /api/v1/documents` (existing, extended) | Additive optional `stage`, `schema`, `from`, `to` filters | R7 |
| `GET /api/v1/documents/{id}/history` (existing) | Event log | R7.3, R8.3 |

- `BoldIdp.Application`: `GetAnalyticsSummaryQuery`, `GetTimeseriesQuery`, `GetCorrectionsQuery`, `GetSourcesQuery`, `GetPipelineQuery`, `GetMonitorOverviewQuery`, `GetErrorLogQuery`, plus a `MetricDefinitions` class that holds the formulas from R9.3 to R9.6 in one place.
- `BoldIdp.Contracts`: DTOs for the endpoints above.
- `BoldIdp.Application/Identity`: a new `AnalyticsPermissions` (`Analytics.Read`). It follows the existing `ReviewPermissions` / `AdminPermissions` pattern: a claim per permission, and a policy name that equals the permission. `RolePermissionMap` grants it to TenantAdmin, SchemaDesigner and ProcessingSupervisor.
- `BoldIdp.Api`: `AnalyticsController` and `MonitorController` with `[Authorize(Policy = AnalyticsPermissions.Read)]` (R11.3), and options `Monitoring:StuckQueueThreshold` (100) and `Monitoring:StuckWindowMinutes` (10) in `appsettings.json`.
- `openspec`: a new leaf-v3 spec `openspec/specs/monitoring-analytics/spec.md`, and the out-of-scope line in `IDP_Specification_Server.MD` updated.

**Client (`bold-idp`)**:
- `services/analytics.service.ts`, `services/monitor.service.ts`, and hooks `useAnalyticsSummary`, `useTimeseries`, `useCorrections`, `useSources`, `usePipeline`, `useMonitorOverview` (30 s refetch), `useErrorLog`.
- Home: `DashboardPage.tsx` rebuilt with `KpiCard`, `UploadDropZone` (wraps the existing `upload.service.ts`), `PipelineTracker`, `AttentionList` and `DocumentsPerDayChart`.
- Monitor: `MonitorPage.tsx` with Syncfusion Tabs for Overview (Grid + 3 Charts), Transactions (Grid with filters in the URL, event-log Dialog) and Errors (search, filters, CSV download).
- Analytics: `AnalyticsPage.tsx` with range chips, KPI cards, a Syncfusion line chart, a bar chart and an AccumulationChart donut.
- Navigation and route guards: reuse `canAccess` in `src/app/access/roleAccess.ts` and the existing `SectionGuard` routes (S-010 identity). The `monitor` case drops `DocumentProcessor` so that it matches R11.1. The `analytics` case already matches.
- `openspec`: a new leaf-v3 spec `openspec/specs/operate/S-011/spec.md`, the `INDEX.md` row, and updated Api-Integration-Map and Api-Mock-Contract-List entries (`analytics/summary`, replacing `analytics/trends` with `analytics/timeseries`).

### Data

- On the `DBProvider` base, data is stored in a database through EF Core: SQL Server or PostgreSQL, chosen by `Database__Provider` (spec `database-backed-repositories`). The metrics are SQL aggregate queries on the existing tables: `bold_documents` (status, `current_stage`, tenant, dates), `bold_reviews`, the document history and audit tables, and `bold_document_extraction_fields`. They use read-only queries (no change tracking), and never load whole tables into memory. No new tables are needed.
- **One database per deployment**: `Database__Provider` picks exactly one engine (`InMemory` by default, `SqlServer` or `PostgreSql`), and every page reads that one database. With `InMemory`, the pages work the same way but the history behind the metrics is lost on restart. Uploaded files are kept in file storage (`Storage__Provider`), not in the database, and these pages never read them.
- **One tenant for now**: until the multi-tenant framework (SDK-015) exists, all data belongs to the default tenant (`default-tenant` spec). The queries still filter by `tenant_id`, so they stay correct once more tenants exist.
- **Indexes**: if the queries need them, add indexes on `(tenant_id, status, current_stage)` and `(tenant_id, created_at)` through a migration. This follows the spec's "real column for anything filtered, grouped or counted" rule.
- **Document source**: R10.3 needs the intake channel (Web upload, API, Email, Folder, Mobile, Connector). DBProvider now has email and watched-folder intake. If `bold_documents` does not already store the channel, add a real nullable `source` column, set it at upload or intake, and report older rows as `Unknown`. This is additive, needs a migration, and stays out of existing DTOs unless they need it.
- **Migrations**: follow the rule in `database-backed-repositories/spec.md`. Before the first release, schema changes regenerate `InitialCreate` for both engines. After the release freeze, each change is a new named migration. Either way `PersistenceModelTests` and `StoredPayloadCompatibilityTests` must pass.
- Time buckets use UTC, unless a tenant time zone setting exists.
- Rates are returned as 0-100 with one decimal place, or `null`, matching the API's confidence scale.

### Error handling

- Each card or chart loads on its own: one failed request shows an inline error with Retry in that card only.
- 401 follows the existing session-expired flow. A 403 from a direct URL shows the access-denied page.
- Invalid query values (`range`, `metric`, `interval`, dates with from > to) return 422 ProblemDetails listing every problem.
- A cross-tenant transaction ID returns 404 (R11.4).
- CSV export failure shows a toast. A truncated export shows a notice (R8.5).
- Upload errors reuse the Upload page's messages (R2.2).

### Testing

- **Server unit tests** (written first from these criteria): each `MetricDefinitions` formula, including denominator 0 giving `null`, and STP counting both a Completed document with no review and one with an approved, uncorrected review, but not a corrected or rejected one; the stuck-queue rule at, below and above the threshold and window; the stage mapping; filling empty time buckets; the CSV escaping of `= + - @` and the 10,000-row truncation.
- **Server integration tests**: each endpoint with seeded documents for two tenants (isolation, cross-tenant 404), 403 without `Analytics.Read`, 422 for bad parameters, the new documents filters, and existing documents list calls unchanged.
- **Client unit tests** (Vitest + Testing Library): KPI delta colours and the "—" no-data state; drop zone validation and keyboard activation; stage clicks routing by role (Document Processor and Manual Review Operator get non-interactive stages and no Monitor or Analytics nav); attention list empty, review and failed states; Monitor tab default, filters kept in the URL, 30 s refetch, CSV call; Analytics range switch reloading all queries; nav hidden by role.
- **Gates**: server `dotnet build` and `dotnet test` (unit, integration and architecture); client typecheck, eslint, build, tests and coverage-diff through `harness.py gate run --lane inner`.

### Risks

- **Interim STP definition**: V1 creates a review for every document, so the PRD's "no human touch" STP would always be 0%. STP therefore counts documents approved without corrections (R9.3). The figure is higher than true STP and close to "Documents without corrections". The difference is that STP counts rejected documents in its denominator. The definition lives only in `MetricDefinitions`, so it can return to the PRD definition when auto-approval exists, with no API or UI change.
- **Query cost on the database**: aggregate queries per request are fine for Phase 1 volumes if they are indexed and done in SQL. Larger tenants will need pre-aggregation or a read replica later (System Design §8.1). Both engines (SQL Server and PostgreSQL) must give the same results, so the integration tests run on both where the test setup allows.
- **Base branch drift**: `DBProvider` is about 80 commits ahead of `development` in each repository. The pull requests target `DBProvider`, and merging it into `development` later is outside this task.
- **Source data**: documents uploaded before the `Source` field is added show as Unknown.
- **Overlap with S-009A monitoring (EPIC-10)**: export monitoring APIs may arrive separately. The Export stage count reads their state when present and must not duplicate it.
- **Contract change**: the client mock `analytics/trends` is replaced. Nothing else is renamed, and the documents filters are additive.

## Notes

- You chose to cover both repositories (client and server).
- You chose to calculate every metric from real data, with no mocked metrics.
- You chose to include the Home upload drop zone and the Error log CSV export. AI insights, AI recommendations and the Monitor Cancel and Restart actions are out of scope.
- You chose prototype-based access: Home for every role; Monitor and Analytics for Tenant Administrator, Schema Designer and Processing Supervisor.
- **STP for now = approved without corrections** (your answer: "Yes"). Documents completed with no review also count. It goes back to the PRD's "no human touch" definition once auto-approval exists.
- **Document Processor does not keep Monitor** (your answer: "No"). Monitor and Analytics are for Tenant Administrator, Schema Designer and Processing Supervisor only. The client's `roleAccess.ts` `monitor` case drops `DocumentProcessor`, and the server's `Analytics.Read` is not granted to it.
- "Analysis" in the request is the reference design's **Analytics** tab.
- **Base branch: `DBProvider`** in both repositories (`essential-studio/bold-idp` and `essential-studio/bold-idp-server`). The work branch `bc/4f9e0a1a` is now based on it (fast-forwarded to `bold-idp` `3b4df700` and `bold-idp-server` `4954c59`), and the pull requests target `DBProvider`.
- The reference design's attached copy only adds Email inbox screens (Integrations) compared to `openspec/reference_design/Bold IDP.html`. Home, Monitor and Analytics are the same in both copies.
- The Monitor transaction list reuses `GET /documents` (extended) instead of a new `/transactions` API, in line with the repository-investigation spec ("no parallel APIs").
- **Stuck-queue rule confirmed** (your answer: "Yes"): a schema is "Stuck, investigate" at 100 or more queued documents with nothing finished for 10 minutes. Both values are per-deployment settings (`Monitoring:StuckQueueThreshold`, `Monitoring:StuckWindowMinutes`), not per tenant.
- **Review-work estimate confirmed** (your answer: "Yes"): "About N min of work" uses the median review time of approved reviews in the last 7 days (lock to decision), or 3 minutes per document when there is no history.
- (added) **Home endpoints need sign-in only** (your answer during step 10): `analytics/summary` and `monitor/pipeline` are open to any signed-in user of the tenant, because Home shows them to every role. The other monitoring endpoints keep `Analytics.Read`. This narrows R11.3 to those five endpoints.
- (added) **Intake source**: `bold_documents.source_system` already stores the channel (`bold-idp-web`, `Email`/`EmailInbox`, `Folder`), so no new column was added. `MetricDefinitions.SourceOf` turns it into the chart labels, and empty values show as Unknown.
- (added) **Charts**: the client has no Syncfusion Charts package, so the pages use the existing `ReferenceVisuals` SVG charts from the reference design. Tables are plain tables, as in the reference layout.
- (added) **Failure reason**: `GET /documents` items gain an optional `failureReason` (the newest Error-category history message) for the Home attention list (R4.3).
- (added) **Cross-tenant 404 (R11.4)**: the new monitoring queries filter by tenant (checked end to end with a second tenant's data present). The existing `GET /documents` list (used by Monitor > Transactions) and `GET /documents/{id}/history` (the event log) still run in the `default-tenant` single-tenant mode: `DocumentViewerSecurity.HasTenantAccess` returns true until SDK-015. So rows written for another tenant id are listed, and a cross-tenant id is not refused with 404 there yet. Today every document belongs to the default tenant, so nothing leaks in practice. Changing the shared tenant rule is left to SDK-015.
- (added) **Work branch**: this session's branch is `bc/0d806fc2` (not `bc/4f9e0a1a`).
- **ADO work item: `IDP-0010`** (your answer). Commits are `IDP-0010: <summary>` and pull request titles are `Feature(IDP-0010): <summary>` in both repositories, in the same format as the earlier `IDP-0000` pull requests (#41 server, #46 client) on `DBProvider`. The PR body uses `.agent/pr-templates/` as-is. The workspace can only push `bc/4f9e0a1a`, so the pull requests come from that branch into `DBProvider`, as #41 and #46 did from `bc/a4e04207-implement-feature`.
