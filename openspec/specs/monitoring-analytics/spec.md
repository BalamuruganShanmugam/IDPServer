# ST-011 Monitoring and Analytics (Home, Monitor, Analytics)

Spec format: leaf-v3
Specification ID: ST-011
Domain: monitoring-analytics
Repository: server
Work item: IDP-0010 (task FEAT-0001)
Client counterpart: `bold-idp` `openspec/specs/operate/S-011/spec.md`

Read-only APIs that compute the Home, Monitor and Analytics metrics from stored data (documents, processing
stages, document history, reviews and field corrections) for the caller's tenant. Nothing is mocked.

## Requirements

### Endpoints (all `GET`; `summary` and `pipeline` need sign-in only because Home shows them to every role; the others require `Analytics.Read`)
- `/api/v1/analytics/summary?range=7d|30d`: documents today/yesterday, STP rate (+ previous period), waiting for review,
  estimated review minutes, average time to complete (+ previous), classifier accuracy, field accuracy, documents without corrections.
- `/api/v1/analytics/timeseries?metric=documents|stp|throughput|queue|duration&range=6h|7d|30d&interval=hour|day`: every bucket present, 0 when empty.
- `/api/v1/analytics/corrections?range=&top=5`: most corrected fields with `share` of reviews that corrected them.
- `/api/v1/analytics/sources?range=`: documents by intake source; rows without a source report `Unknown`.
- `/api/v1/monitor/pipeline`: counts per UI stage in fixed order Ingest, OCR, Classify, Extract, Validate, Review, Export.
- `/api/v1/monitor/overview`: one row per schema with queue, throughput per hour, STP, accuracy, health (`Healthy` | `Stuck`) and `generatedAt`.
- `/api/v1/monitor/errors?q=&level=&schema=&from=&to=&page=&pageSize=` and `format=csv`: error/warning events, newest first. CSV is capped at 10,000 rows (`X-Truncated: true` when cut) and cells starting with `= + - @` are escaped.
- `GET /api/v1/documents` items gain an optional `failureReason` (Failed documents: the newest Error-category history message).
- `GET /api/v1/documents` gains optional `stage` (Ingest, OCR, Classify, Extract, Validate, Review), `from`, `to` filters; `schema` already existed (additive; existing calls unchanged).

### Metric definitions (one place: `MetricDefinitions`)
- Rates are 0-100 with one decimal, or `null` when the denominator is 0.
- STP (interim, while V1 reviews every document): finished documents that reached Completed with no review, or with an approved review that modified no field, divided by finished documents (Completed or Rejected).
- Classifier accuracy: reviewed documents whose document type was not overridden / reviewed documents.
- Field extraction accuracy: reviewed fields not modified / reviewed fields, in approved reviews.
- Documents without corrections: approved reviews with no modified field / approved reviews.
- Review-work estimate: waiting × median review time (lock to decision) of approved reviews in the last 7 days; 3 minutes when there is no history.
- Stuck: queue ≥ `Monitoring:StuckQueueThreshold` (100) and nothing left processing for `Monitoring:StuckWindowMinutes` (10). Per deployment.

### Access and isolation
- `Analytics.Read` is granted to TenantAdmin, SchemaDesigner and ProcessingSupervisor; without it, timeseries, corrections, sources, overview and errors return 403 ProblemDetails.
- `analytics/summary` and `monitor/pipeline` need only a signed-in user (decision with the user, FEAT-0001): Home shows its KPIs and pipeline to every role. Not signed in: 401 ProblemDetails.
- Every result is computed only from the caller's tenant; another tenant's document id returns 404.
- Invalid `range`, `metric`, `interval` or `from > to` returns 422 ProblemDetails.

### Out of scope
AI insights and recommendations, Cancel/Restart of transactions, executive and SLA metrics, real-time push.

### How it is built
- `IMonitoringReadStore` (Application) holds the facts each query needs. With a database provider, `DatabaseMonitoringReadStore` answers with grouped
  SQL counts and narrow, period-bounded projections (`AsNoTracking`); with `InMemory`, `RepositoryMonitoringReadStore` uses the repositories. The same
  test cases run against both (`MonitoringQueryTests`, `DatabaseMonitoringQueryTests` on PostgreSQL via `BOLDIDP_TEST_POSTGRES`).
- Field corrections compare each approved field with the review's original snapshot. A document type is "overridden" when its
  `classification_source` is `ManualOverride`. Throughput, queue and duration come from `bold_processing_jobs` (Completed or Failed = finished).
- Intake source is the existing `source_system` column, labelled by `MetricDefinitions.SourceOf`; no new column. Two indexes were added to
  `bold_documents`: `(tenant_id, status, current_stage)` and `(tenant_id, created_at)` (InitialCreate regenerated, pre-release rule).
- The Export stage counts export jobs not yet delivered (Pending, Queued, Exporting, Failed awaiting retry).
- The error log reads the documents' audit trail (Error category; ExtractionFallbackUsed, ExtractionEmpty and ValidationFailed are warnings).
  The trail is JSON, so only documents changed in the period are read.
- The Monitor overview adds a "Document type classifier" row (Kind = Classification) after the enabled schemas.
- 401/403 on these routes return application/problem+json (`MonitoringProblemDetailsMiddleware`); 422 lists every bad value.
- The mock `/api/v1/analytics/summary` and `/trends` controller was removed; the real controller replaces it.

### Known limitations
- Documents that fail validation rules or are auto-approved are counted by the same definitions; an auto-approved document counts as straight-through.
- Pipeline order in the answer is Ingest, OCR, Classify, Extract, Validate, Review, Export; the client shows the same order.
- Pipeline counts are snapshots of stored stages. OCR counts `OCRProcessing` and `OCRCompleted`; Validate counts `ValidationRequired`. A stage that starts and finishes between requests may not appear on the card.
- The documents list (`GET /documents`) still filters in memory, as before this change; the new filters follow the existing ones.
- `appsettings.Development.json` points at a developer SQL Server; tests run with `Database__Provider=InMemory`.

## Implementation Log
| Task | Scope | Notes |
|---|---|---|
| FEAT-0001 (IDP-0010) | Analytics summary/timeseries/corrections/sources, Monitor pipeline/overview/errors (+CSV), `Analytics.Read`, documents list stage/from/to filters, two indexes | Tests: MetricDefinitions, query cases on InMemory and PostgreSQL, API (200/403/422/CSV, per-role sign-in), documents filters. `harness.py gate run --lane inner` NOT RUN (harness crashes on the list-form `gates` in harness.yaml; user chose to skip). |
| TASK-0013 (IDP-0013) | `GET /api/v1/monitor/schema-health` (`Analytics.Read`): per schema package extraction accuracy, reviewed documents and label; `MetricDefinitions.SchemaAccuracy`/`SchemaHealth`; `ReviewedFieldRow.Empty` | Accuracy = approved reviews' fields unchanged / reviewed fields; filled-in missing fields count as incorrect, fields empty before and after are left out; rejected reviews ignored; label thresholds 80, 50 and minimum 5 documents; computed on read from stored original and approved values, so a completed review shows on the next read. Original values are never written (review save only updates the current value). Tests: `SchemaHealthTests`. Package is matched by schema name (unique among active packages). |
| BUG-0026 (IDP-0026) | `GET /documents?stage=Export` (Monitor > Transactions) via `MetricDefinitions.IsInExport`; the Home Export count (`CountPendingExportsAsync`, in-memory and database) uses the same rule, so manual and auto approved documents are both counted once their export succeeds (`HomeExportCountTests`) | Export = documents with a successfully exported job; pending, queued, exporting, failed or no job are excluded. `GetDocumentsQueryHandler` takes the export job repository (optional) and reads it only for `stage=Export`. Tests: `DocumentListFilterTests.Export_Stage_Lists_Only_Successfully_Exported_Documents`. Unit suite: 5 pre-existing failures (`StoredPayloadCompatibilityTests`, `BackgroundDocumentProcessorTests`) fail on the base branch too. |
| TASK-0008 | Classifier accuracy counts rejected and unclassified (Unknown / Document Classifier / empty type) documents as reviewed, and unclassified as wrong; corrections ordered by correction count | Tests: MetricDefinitionsTests (classifier, field accuracy). |

| T-live-pipeline-counts | Add OCR to the live pipeline counts and return it after Ingest. | Focused monitoring unit and API tests passed. |
| SPEC-REVIEW | Docs only, 2026-12-23 | Limitations checked against the code at 6f0fd84. Tests NOT RUN. |
