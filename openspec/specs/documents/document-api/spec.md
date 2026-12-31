# Documents API

Spec format: leaf-v3
Specification ID: SV-DOCUMENTS
Domain: documents
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

Upload, lists, document reads, classification override, reprocess, delete and data export. What happens between upload and review is SV-PIPELINE. History is S-HIST, the investigation endpoints are S-002R. Client: C-DOCUMENTS in bold-idp.

Code: `DocumentsController` in `src/BoldIdp.Api/Controllers/Controllers.cs`, `src/BoldIdp.Application/Documents.cs`, `MappingProfiles.cs`, `Processing/`.

## 1. Lifecycle

`DocumentContext.TransitionTo` is the only way to change the status.

| From | To |
|---|---|
| Uploaded | Processing, Failed |
| Processing | Ready, ReviewRequired, Failed |
| Ready | Completed, Failed |
| ReviewRequired | Completed, Rejected, Processing, Failed |
| Rejected | Processing |
| Failed | Processing |
| Completed | Archived |
| Archived | none |

Ready, ReviewRequired and Completed also need document type, confidence between 0 and 1, schema name and version. A refused move is 409 through the API. `CurrentStage` and `Progress` are detail only and never decide the status.

InReview is not a document status. It is the review's status; lists that show it join the review.

## 2. Upload

`POST /documents/upload`, `Documents.Upload`, multipart.

- Limit 50 MB (413); an empty file is 400. One file per call, in `Document`.
- Accepted: pdf, png, jpg, jpeg, by extension and content type. An unsupported type is refused by a validator and answers 400.
- `TenantId` is ignored. `UserId` from the form is stored as the uploader and used in the audit trail; it is not compared with the session (SG-10). `SourceSystem` is free text.
- Order matters: file, document record, job, full document, then the queue entry last, so the worker never sees a missing document.

Intake connectors send the same `UploadDocumentCommand`.

## 3. Reads

| Endpoint | Notes |
|---|---|
| `GET /documents` | filters `status`, `type`, `assignedTo`, `confidence`, `source`, `search`, `schema`, `stage`, `from`, `to`, `page`, `pageSize` (at most 200). The `X-Total-Count` header holds the number of all matches, without paging; browsers on an allowed address may read it |
| `GET /documents/{id}` | the repository detail; 404 with `succeeded: false` for an unknown document |
| `GET /documents/repository` | every document the caller may see, without paging; adds the newest review id and status |
| `GET /documents/recent`, `/dashboard-summary` | small lists and counts |
| `GET /documents/{id}/workspace`, `/extraction`, `/viewer-metadata`, `/content`, `/file`, `/download` | document page |
| `GET /documents/{id}/status` | the document's status, also after a review; 404 once it is deleted |
| `GET /documents/{id}/fields` | approved values, else the reviewer's current values, else extracted; fields without a value are left out |
| `GET /documents/{id}/export/{format}` | json, xml, csv, xlsx, shaped by the schema: approved values, else the reviewer's current values, else extracted; 404 without data |

Both lists load all documents of the tenant and filter in memory (SG-13).

Images are converted to PDF for viewing on request and cached in memory; if conversion fails the original is served.

Schema scope: the lists, both dashboards and every route with a document id respect it, `GET /processing/jobs/{id}/progress` too. A document outside the caller's schemas is answered with 404, and in a group call it is skipped with "Document not found.".

| Call | The schema must be in |
|---|---|
| all reads and data exports | any of the caller's roles |
| override, reprocess, reprocess groups and their counts | a role with `Documents.Classify` |
| delete | a role with `Documents.Upload` |

A document without a schema (just uploaded, or not readable) is open to every signed-in user, so that the uploader can follow it. A document of an unrecognised type has the schema of the built-in package "Document Classification": a limited user sees it only when the role includes that package. The same holds for a file that turns out to belong to a schema the uploader does not have; the client then stops asking for its status.

`ViewerContextResolver` sets `CanDownload` and `CanReview` from the roles TenantAdmin and "Reviewer". No role is called Reviewer, so only administrators pass `?download=true`, history export and those flags. The plain `/download` route has no such check (SG-14).

## 4. Classification override

`POST /documents/{id}/classification/override` with `documentType` and `reason`, both required. Sets confidence 1.0 and source ManualOverride, resolves the schema again, and moves the document to Processing with stage ClassificationCompleted.

No job is queued and an open review is not closed. The document stays in Processing: reprocess and delete refuse it, until a restart lets the backfill return it to ReviewRequired (SG-07). The client sends no reason, so today the call fails first (SG-04).

## 5. Reprocess

`POST /documents/{id}/reprocess?reextract=` and `POST /documents/reprocess {documentIds | scope, reextract}`, `Documents.Classify`, at most 500.

| Status | Result |
|---|---|
| ReviewRequired | the open review is closed as Superseded, the document goes back to Processing, a job is queued |
| Failed | queued, unless the file itself is blank or damaged |
| Processing, Uploaded | skipped |
| Completed, Archived, Rejected | skipped. Rejected may move to Processing, but this service refuses it |

`reextract: false` classifies again from the saved extraction. Scopes: `unclassified`, `failed`, `notApproved`; `notApproved` means in review or failed, not rejected, although a comment says otherwise.

The bulk call answers 202 with `queued` and `skipped`.

## 6. Delete

`DELETE /documents/{id}`, `POST /documents/delete`, `Documents.Upload`, at most 500. Removes reviews, extraction, the document and then the file. Skipped while processing or in review. Kept: signed review audit, export history and delivered data. A file that cannot be removed is listed in `filesNotRemoved`.

## Acceptance Criteria

- AC-1 Every status change follows section 1.
- AC-2 A document is registered before its job can run.
- AC-3 Another tenant's document is reported as not found by delete.

Tests: `DocumentLifecycleTests`, `DocumentDeleteTests`, `DocumentViewScopeTests`, `DocumentMappingProfileTests` in `tests/BoldIdp.UnitTests/`; `LifecycleApiTests`, `ViewerImageFlowTests` in `tests/BoldIdp.IntegrationTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-30 | T-901 | not assigned | change | Only PDF, PNG and JPEG are accepted; TIFF, DOC and DOCX are refused. The answer to an unsupported type is corrected to 400 | 2 |
| 2026-12-30 | TBD | not assigned | bugfix | `/status` stayed `ReviewRequired` after a review and answered for deleted documents; `/fields` left out what a reviewer corrected | 2 |
| 2026-12-30 | T-0001 | not assigned | api-change | `GET /documents` sends `X-Total-Count`; `GET /documents/{id}` answers 404 instead of 200 for an unknown document; the sample controllers for `/tenants`, `/processing/ocr`, `/extraction`, `/stages`, `/review` and `/admin/summary`, `/health` are removed (SG-26) | 3 |
| 2026-12-30 | T-0001 | not assigned | bugfix | `GET /documents/{id}/ocr` set the document back to `Processing` and added history events on every read; it now only returns the saved OCR text | 3 |
| 2026-12-31 | T-007 | not assigned | bugfix | SG-06: a user limited to some schemas could read, override, reprocess and delete documents of other schemas by id. All routes with a document id, group calls and job progress now check the schema and answer 404. Users without a limit see no change. `DocumentScopeApiTests`, `DocumentScopeTests` and a rule in `SecurityRulesTests` | 3 |
| 2026-12-31 | T-008 | not assigned | bugfix | SG-32: `/dashboard` listed the newest documents of all schemas to a user limited to some, and both dashboards counted them. They now show the documents of the caller's schemas. Users without a limit see no change. `DocumentScopeApiTests`, `DocumentScopeTests` | 3 |
