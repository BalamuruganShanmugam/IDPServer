# IDP Server Specification

| | |
|---|---|
| Product | Bold IDP Server (Intelligent Document Processing) |
| Task | 1066460 - Improve the schema module workflow in the IDP solution |
| Basis | Current code on branch `bc/dce97a11-idp-client-server` (PR #24 into `1066460-schema-imp`) |
| Status | Describes implemented behavior. Items under "Known Limitations" are not implemented. |
| Monitoring and analytics | Read-only Home, Monitor and Analytics APIs: see `openspec/specs/monitoring-analytics/spec.md` (ST-011). |
| Out of scope | Administration screens, authentication, authorization policy design, notifications, email, Teams |

---

> Product overview. Details and later changes are in the leaf specs (`openspec/specs/INDEX.md`), which win over this file. Statements known to be out of date, checked at commit 6f0fd84:
>
> - Section 2: data can be stored in PostgreSQL or SQL Server with migrations; in memory is only the default (SV-FOUNDATION).
> - Section 3: extraction runs before classification. Not every document is reviewed: automatic approval exists (SV-PIPELINE).
> - Section 4.2: field weights, regex patterns and phrases do not affect the score; ticked fields do not either (SV-PIPELINE section 4).
> - Section 4.4: field threshold is 90 unless the schema sets one; `lockedByName` is filled; Superseded is a fifth review status (SV-REVIEW).
> - Section 4.7 and 5: deliveries to REST, databases and SFTP are implemented (SV-EXPORT). The route list is `Server-Api-Map.md`.

## 1. Purpose

The server ingests documents, classifies them against schema packages, extracts fields, validates them against stored rules, routes them to human review, records the approve/reject decision, and exposes the result for a later export step. The client (Schema Designer, Repository, Review viewer) drives all of this through a versioned REST API (`/api/v1`).

## 2. Architecture

Layered .NET 10 solution:

| Project | Responsibility |
|---|---|
| `BoldIdp.Api` | Controllers, ETag/If-Match handling, package zip import/export |
| `BoldIdp.Application` | MediatR commands/queries, processing pipeline, classification, validation engine, review services |
| `BoldIdp.Domain` | Document, Review aggregate, Schema package model, lifecycle rules |
| `BoldIdp.Contracts` | Public DTOs |
| `BoldIdp.Infrastructure` | Repositories (in memory and EF Core), storage, OCR and extraction, dispatchers, mail, SFTP, AI client |
| `BoldIdp.BackgroundJobs` | Job hosting |

Persistence: in memory by default, PostgreSQL or SQL Server by configuration, with EF Core migrations.

## 3. End-to-end workflow

```mermaid
flowchart TD
    A[Upload<br/>POST /documents/upload] --> B{Valid type?<br/>PDF PNG JPG JPEG TIF TIFF DOC DOCX}
    B -- no --> B1[422 rejected]
    B -- yes --> C[Status: Uploaded -> Processing<br/>Job queued]
    C --> D[OCR, then field extraction]
    D --> E[Classification<br/>hybrid: classification fields + keywords/regex]
    E --> F{Score >= minimumMatchScore?}
    F -- no --> G[Document type Unknown<br/>fallback schema]
    F -- yes --> H{autoAssignSchema?}
    H -- yes --> I[Schema assigned]
    H -- no --> G
    I --> J[Match fields to the schema, optional AI]
    G --> J
    J --> AA{Required fields found<br/>above their thresholds?}
    AA -- yes --> R2[Completed<br/>auto-approved]
    R2 --> T
    AA -- no --> K[Validation engine<br/>stored rules of the schema package]
    K --> L[Review requested<br/>reasons: failed error rule, missing required,<br/>low confidence, requireManualReview,<br/>otherwise ManualReviewRequired]
    L --> N[Review created: NeedsReview<br/>Status: ReviewRequired]
    N --> O[Reviewer locks review<br/>InReview]
    O --> P[Edit fields / save draft]
    P --> Q{Decision}
    Q -- Approve --> R[Review Approved<br/>Status: Completed]
    Q -- Reject --> S[Review Rejected<br/>Status: Rejected]
    S -. reprocess .-> C
    R --> T[Export to destinations<br/>REST, database, SFTP]
    C -. failure .-> X[Status: Failed]
    D -. failure .-> X
    J -. failure .-> X
    X -. retry .-> C
```

### 3.1 Document status lifecycle

```mermaid
stateDiagram-v2
    [*] --> Uploaded
    Uploaded --> Processing
    Uploaded --> Failed
    Processing --> Ready: auto approval
    Processing --> ReviewRequired
    Processing --> Failed
    Ready --> Completed
    Ready --> Failed
    ReviewRequired --> Completed: approve
    ReviewRequired --> Rejected: reject
    ReviewRequired --> Processing: reprocess
    ReviewRequired --> Failed
    Rejected --> Processing: reprocess
    Failed --> Processing: retry
    Completed --> Archived
    Archived --> [*]
```

Rules enforced in `DocumentContext.TransitionTo`:
- Any move not in the diagram throws a lifecycle error.
- Moving to `Ready`, `ReviewRequired` or `Completed` requires `DocumentType`, `ClassificationConfidence` (0-1), `SchemaName` and `SchemaVersion`.
- `Archived` is terminal and read-only.
- `Rejected` was added by this task; its numeric value is 7.

`ProcessingStage` is progress detail only (Registered, Queued, OCR*, Classification*, Extraction*, ValidationRequired, Approved, Completed, Failed, InReview, Rejected, ReprocessRequired) and never decides the status.

### 3.2 Review lifecycle (aggregate)

```mermaid
stateDiagram-v2
    [*] --> NeedsReview: created
    NeedsReview --> InReview: start / lock
    InReview --> InReview: save draft
    InReview --> Approved: approve
    InReview --> Rejected: reject
    Approved --> [*]
    Rejected --> [*]
```

The aggregate Review API (`/reviews/...`) is the primary review workflow. The document-based API (`/documents/{id}/review/...`) is **legacy** and kept for compatibility.

### 3.3 Sequence: review and decision

```mermaid
sequenceDiagram
    participant UI as Client
    participant API as Reviews API
    participant R as Review aggregate
    participant D as Document
    UI->>API: GET /reviews/{id}/workspace
    API-->>UI: fields (0-100 confidence, isModified), summary, viewer, validation
    UI->>API: POST /reviews/{id}/lock
    API->>R: acquire lock (LockedBy, ExpiresAt)
    UI->>API: POST /reviews/{id}/draft (modifiedFields, notes, rowVersion)
    UI->>API: POST /reviews/{id}/approve or /reject
    API->>R: record ApprovedBy/At/Comments or RejectedBy/At/Reason/Comments
    R-->>D: event drain syncs status (Completed or Rejected)
    API-->>UI: decision response
```

## 4. Modules

### 4.1 Schema

A schema package (`SchemaPackage`) holds: metadata, `schema`, `classifier`, `mappings`, `validation` (rules and review settings), `tests`, `documentation`, test assets.

Field (`FieldDefinition`):

| Property | Notes |
|---|---|
| `name` | Required, unique key |
| `displayName` | Optional; derived from `name` when empty; max 100 |
| `dataType` | `string, number, decimal, integer, date, boolean, currency, table, address, array, object` (lowercase). Client `type` maps to this property. Missing values are inferred from the field name on load |
| `required` | boolean |
| `hints`, `pattern`, `allowedValues`, `displayOrder` | Optional |

Versioning: `schemaVersion` (major.minor) and `packageVersion` (semver) are persisted and returned. Saves use `ETag` / `If-Match` on the package version.

Package lifecycle: create, duplicate (simple/advanced), enable, disable, archive (delete), restore, purge, export (zip/tar), import with analyze / conflict resolution / validate steps. Size limits are configured in `appsettings.json` (`MaxFileSizeBytes`, package size).

### 4.2 Classifier

Hybrid classification: schema-based **classification fields** and the legacy **keywords, example phrases and regex patterns** both contribute to the score. The legacy signals are intentionally not removed.

Designer contract:

```json
{
  "classifier": {
    "minimumMatchScore": 70,
    "autoAssignSchema": true,
    "classificationFields": [
      { "fieldName": "AccountNumber", "enabled": true, "weight": "High" }
    ]
  }
}
```

| Item | Behavior |
|---|---|
| `minimumMatchScore` | Integer 0-100; takes precedence over legacy `threshold` (0-1) |
| `autoAssignSchema` | When false, the document type is reported but the schema falls back until a person assigns it |
| `weight` | `High`, `Medium`, `Low` (case-insensitive); contributes 0.3 / 0.2 / 0.1 when the field was extracted with a value |
| Schema relationship | `fieldName` must exist in `schema.fields` (case-insensitive), no duplicates; checked on classifier save, designer save and package import. Violations return 422 |
| Runtime | Highest score wins; ties broken by document type name; no match gives `Unknown` with confidence 0 |

### 4.3 Validation

Stored model (unchanged, backward compatible) `ValidationRuleDefinition`:
`id, name, description, fieldName, ruleType, parameters, errorMessage, enabled, severity (error|warning|info), minimumConfidence (0-100)`.

Rule types executed by the engine (`ValidationRuleEngine`): `required`, `pattern` (regex, 100 ms timeout), `minValue`, `maxValue`, `range`, `date`, `list`, `minLength`, `maxLength`, plus `minimumConfidence` on any rule. `crossField` and `custom` rules are stored but not executed by this engine.

Review settings (stored with the package): `requireManualReview`, `highlightFailedFields`, `blockExportOnValidationFailure`.

**Client contract and translation layer**

`GET/PUT /schema-packages/{id}/validation/client` translates between the client shape and the stored model:

```json
{
  "rules": [
    { "fieldName": "accountNumber", "required": true, "validationType": "Regex",
      "rule": "^[0-9]{8,18}$", "minimumConfidence": 90 }
  ],
  "reviewSettings": { "requireManualReview": true, "highlightFailedFields": true, "blockExportOnValidationFailure": true }
}
```

| Client `validationType` | Stored rule | `rule` string |
|---|---|---|
| `None` | no rule beyond required / confidence | empty |
| `Regex` | `pattern` | the regular expression |
| `Number` | `minValue` / `maxValue` / `range` | `min,max` (either side may be empty) |
| `Date` | `date` | optional format |
| `Length` | `minLength` / `maxLength` | `min,max` |
| `List` | `list` | comma-separated values |

`required: true` becomes a `required` rule. Rules the client cannot express (crossField, custom, disabled) are preserved on save and hidden on read. Invalid input returns 422 with every problem listed. The `rule` string formats are a server proposal pending client confirmation.

**Runtime effects**
- Review creation runs the rules for the document's schema package (looked up by schema name among enabled packages). A failed error-level rule adds the `ValidationError` reason and sets the field to `NeedsReview`.
- `requireManualReview` forces a review even when no rule fails.
- The review workspace returns a `validation` block: `requireManualReview`, `highlightFailedFields`, `blockExportOnValidationFailure`, `exportBlocked`, `issueCount`, `issues[]`.
- Rules are read from the package's current state, not snapshotted with the review.

### 4.4 Review

`GET /reviews/{reviewId}/workspace` returns `review`, `summary`, `viewer`, `fields`, `validation`.

| Item | Detail |
|---|---|
| Field | `id, fieldName, value, confidence (0-100), source, pageNumber, validationStatus (Validated, NeedsReview, Missing, Modified), isModified, location` |
| Summary | `totalFields, validatedFields, needsReviewFields, missingFields, modifiedFields, lowConfidenceFields, issueCount, overallConfidence (0-100)` |
| Low confidence | A field with a value and confidence below 0.80 (internal scale) |
| Review status | `NeedsReview`, `InReview`, `Approved`, `Rejected` |
| Lock | `lockedBy` (id), `lockedByName` (currently always null - no user store), `acquiredAt`, `expiresAt`, `isOwnedByCaller` |
| Concurrency | `rowVersion` / ETag on draft, approve, reject |

Review reasons: `LowConfidence, MissingRequiredField, ValidationError, ClassificationUncertain, ManualReviewRequired`.

**Confidence scale:** the API uses 0-100; the domain uses 0-1. Conversion happens at the DTO boundary (`ConfidenceScale`). This applies to the review workspace; the legacy document-review DTOs are unchanged.

### 4.5 Approval

| Action | Endpoint | Body |
|---|---|---|
| Approve | `POST /reviews/{id}/approve` | `modifiedFields[]`, `notes`, `rowVersion` |
| Reject | `POST /reviews/{id}/reject` | `reason` (max 100), `notes` (required, max 2000), `rowVersion` |

The client `action` property is not used; approve and reject are separate routes.

Audit recorded on the review: `ApprovedBy, ApprovedAt, ApprovalComments` and `RejectedBy, RejectedAt, RejectionReason, RejectionComments`. They are exposed on the workspace as `approval` and `rejection`. Approve requires all required fields resolved. Reject sets the document to `Rejected`. Legacy `CompletedBy/CompletedAt/Notes` remain. A full event audit trail (`/reviews/{id}/audit`, export) exists.

### 4.6 Repository (documents)

Repository statuses: `Uploaded, Processing, ReviewRequired, Ready, Completed, Rejected, Failed, Archived`.

`GET /documents/dashboard-summary` returns `total, processing, needsReview, reviewRequired, ready, completed, failed, archived, rejected`. The buckets partition all documents. Inbox filter accepts: reviewrequired / needsreview, ready, completed / approved, failed, archived, rejected, processing.

### 4.7 Export mapping

```json
{
  "destinationType": "CustomApi",
  "apiConfiguration": { "endpointUrl": "https://...", "httpMethod": "POST" },
  "mappings": [
    { "schemaFieldName": "accountNumber", "apiFieldName": "account_no",
      "transform": "None", "required": true, "defaultValue": "" }
  ]
}
```

| Item | Detail |
|---|---|
| Destination | `CustomApi` via the designer endpoint (other destinations are preserved untouched) |
| `httpMethod` | `POST`, `PUT`, `PATCH` |
| `endpointUrl` | Absolute https URL; no credentials or fragment |
| Transform | `None, DateISO, Number, Currency, Uppercase, Lowercase, Trim` (case-insensitive); the stored model also has `lookup, custom, properCase, dateFormat, numberFormat` |
| Schema relationship | `schemaFieldName` must exist in the schema |
| Empty mapping | No entries and empty endpoint removes the CustomApi mapping |

Sending data to the endpoint is **not implemented** (future).

### 4.8 Image-to-PDF

| Item | Detail |
|---|---|
| Upload types | PDF, PNG, JPG, JPEG, TIF, TIFF, DOC, DOCX |
| Conversion | Syncfusion PDF library; PNG, JPEG and multi-frame TIFF become a PDF with one page per frame, sized to the image |
| When | On demand, when the content endpoint is called for viewing (not for download). Cached in memory (64 entries, per instance), not stored |
| Fallback | If conversion fails the original file is served |
| Metadata | Viewer metadata and review workspace viewer return `viewerDocumentUrl` and `isConvertedToPdf`; the viewer also returns `servedContentType` (`application/pdf` for converted images) |

### 4.9 API contract (combined)

`GET /schema-packages/{id}/designer` returns `{ classifier, validation, exportMapping }`; `PUT` saves any subset and leaves omitted parts unchanged (If-Match required). Round trip through save, load, zip export and import is covered by integration tests.

## 5. API summary

Base: `/api/v1`

| Area | Endpoints |
|---|---|
| Documents | `POST documents/upload`; `GET documents`, `documents/{id}`, `documents/repository`, `documents/recent`, `documents/dashboard-summary`; `.../{id}/classification` (+ `POST .../override`), `/ocr`, `/extraction`, `/content`, `/file`, `/download`, `/details`, `/summary`, `/fields`, `/history`, `/history/export/{format}`, `/viewer-metadata`, `/workspace`, `/review-workspace`, `/status` |
| Processing | `GET processing/jobs/{jobId}/progress` |
| Review (primary) | `GET reviews`, `reviews/stats`, `reviews/{id}/workspace`, `/audit`, `/history`, `/audit/export`; `POST reviews/{id}/lock`, `/unlock`, `/draft`, `/approve`, `/reject`, `/assign`, `/reassign` |
| Review (legacy) | `GET/POST documents/{id}/review`, `/fields`, `/save`, `/approve`, `/reject` |
| Schema packages | catalog, CRUD, `schema`, `schema/fields`, `schema/rules`, `classifier` (+ keywords, patterns, rules, llm), `mapping` (+ entries, destinations), `validation` (+ rules, `configuration`, `client`), `designer`, `validate`, `validate/rules`, `test-assets` (+ cases, files, run, results), `readme`, `documentation`, duplicate, enable/disable, archive/restore, export, import |

Conventions: JSON; errors use ProblemDetails (review endpoints use `application/problem+json`); 404 cross-tenant; 409 state conflict; 422 validation; 423 locked. Package writes use ETag / If-Match.

## 6. Cross-cutting rules

- **Tenant isolation:** review queries validate tenant context; cross-tenant access returns 404.
- **Concurrency:** review writes use `rowVersion`; package writes use ETag.
- **Idempotency:** review decisions replay safely using correlation ids and audit lookup.
- **Events:** review domain events are drained to the audit store; a failed publish is recorded for retry.
- **Security of regex:** all user-supplied regexes use a 100 ms timeout.

## 7. Backward compatibility

| Area | Risk | Notes |
|---|---|---|
| Stored packages and built-in templates | Low | Validation stored format unchanged; missing fields defaulted or inferred |
| Review workspace confidence | Medium | Output changed from 0-1 to 0-100 |
| Adding `Rejected` status | Medium | Consumers that switch on `DocumentStatus` must handle the new value; dashboard buckets include it |
| Legacy classification signals | Low | Retained |

## 8. Known limitations and open items

1. **BMP and WEBP uploads** are not supported; the Syncfusion PDF library used here only decodes JPEG and PNG (TIFF through its imaging package). Needs a decision on an additional decoder.
2. Image conversion is on demand and not persisted; `isConvertedToPdf` describes that on-demand behavior.
3. **No export step:** `exportBlocked` is a flag only; nothing posts to the Custom API.
4. `lockedByName` and `assignedToName` are null (no user store).
5. The legacy document-review flow still merges approve/reject comments into one field and uses the old 0-1 confidence DTOs.
6. Two rule models coexist: the older `SchemaRules` executor (`validate/rules`) and the `ValidationRuleDefinition` engine.
7. Validation `rule` string formats (section 4.3) await client confirmation.
8. `crossField` and `custom` validation rules are not executed.
9. Persistence is in-memory; a durable store and migrations are future work.
10. One backfill integration test (`ReviewRecordSyncTests.Backfill_Repairs_Tenant...`) failed once and then passed on repeated runs.

## 9. Verification

`dotnet test BoldIdp.Server.sln` on this branch: 1176 unit, 231 integration (6 skipped), 24 architecture - all passing. Coverage added by this task: lifecycle matrix with `Rejected`, dashboard counter, viewer metadata flags, review summary and 0-100 scale, approval/rejection audit, validation engine (all rule types), client validation translator, validation API round trip, validation-driven review routing, workspace validation block, and a classifier/validation/export-mapping round trip through save, load, export and import.
