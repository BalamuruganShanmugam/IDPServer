# S-009E REST API Sources (server)

Spec format: leaf-v3
Specification ID: S-009E
Domain: integrations
Repository: server (client counterpart: bold-idp `openspec/specs/integrations/S-009E/spec.md`)
Work item: IDP-273473
Status: IMPLEMENTED

## 1. What to build

A tenant admin creates a **REST API source**. Bold IDP gives it an HTTPS endpoint and an API key (and an HMAC secret when signing is on). An external system then `POST`s one to 20 PDF, JPG or PNG files per request to the endpoint (`ApiIntakeRules.MaxBatchFiles`; one file keeps the single-document answer, several return a list). Bold IDP checks the caller, stores the file through the **existing upload pipeline** (`UploadDocumentCommand`), and returns `202 Accepted` with a document id. The caller can poll a status endpoint for the result.

### 1.1 In scope (this spec)

| Requirement id | Item | Where |
| --- | --- | --- |
| FR-01, FR-02, FR-07 | Create, list and view sources; endpoint and credentials generated on save | SRV-08, SRV-09, CLI-03..06 |
| FR-03, FR-04 | Secrets shown once; copy buttons | CLI-05 |
| FR-05 | Regenerate API key / HMAC secret with grace period (None, 1 h, 24 h, 7 d); revoke previous early | SRV-08, CLI-06 |
| FR-06 | Edit, disable, enable, delete (typed confirmation); signing on/off | SRV-08, CLI-06 |
| FR-08..FR-13 | Upload contract, API key check, HMAC check, idempotency (7 days), 202 response, error codes | SRV-10 |
| FR-14 | Sample requests (cURL, C#, Node.js, Python) | CLI-02 |
| FR-15, FR-16 | PDF, JPG, PNG only (detected from content); size limit per source; 500-page limit; unreadable files | SRV-02, SRV-06, SRV-10 |
| FR-17 | Automatic classification through the normal pipeline | SRV-10 (uses `UploadDocumentCommand`) |
| FR-18 | Status endpoint | SRV-11 |
| SR-01..SR-08 | HTTPS, hashed key, encrypted secret, permissions, rate limits, failed-auth IP block, audit, IP allowlist | SRV-02..SRV-11 |
| SR-09 (part) | Monthly page limit for pages received through REST API sources | SRV-11 |
| NFR-01, NFR-03, NFR-04 | Request size, activity view, logging | SRV-10, CLI-06 |

### 1.2 Not in this spec (do not build)

These items of the requirement need work outside this feature. They are listed so nobody builds half of them.

| Requirement id | Item | Why it is not here | Follow-up |
| --- | --- | --- | --- |
| FR-20 | 30-day retention purge and `DELETE …/documents/{id}` | Bold IDP has no service that deletes a document from every store (records, context, extraction, review, file). Building one is its own feature. | Separate spec: "Document purge service". |
| SR-09 (rest) | Counting pages from *every* channel; e-mail and in-app notifications at 80 % / 100 % | No licence store or notification service exists. This spec counts REST API pages only and writes admin audit + log entries at 80 % and 100 %. | Separate spec: "Tenant licence and usage". |
| FR-19 (later) | Webhook callbacks | Deferred by decision. | Next release. |
| SR-05 (part) | Per-source rate limits changed by an admin in the UI | Limits come from configuration (section 8). | Later. |
| UI-01 (part) | Tenant admin changes the 500-page limit in the UI | Configuration only (`ApiIntake:MaxPagesPerDocument`). | Later. |
| — | Test-mode keys, antivirus scanning, OAuth 2.0, batch uploads, TIFF | Out of scope by decision. | — |

### 1.3 Fixed decisions (do not change)

1. Permissions reuse the existing integration permissions: **`Integrations.Read`** (view) and **`Integrations.Manage`** (change). Policy names are `EmailIntakePermissions.Read` / `EmailIntakePermissions.Manage`. `RolePermissionMap` is not changed.
2. The API key travels in the **`X-Api-Key`** header, never `Authorization: Bearer` (Bearer is the user session scheme).
3. A caller is identified by the **public id in the URL + the API key**. The key is compared with the stored hash of that source only.
4. HMAC: `X-Timestamp` = Unix seconds; signed bytes = UTF-8 of `"{timestamp}."` followed by the **raw request body bytes**; key = UTF-8 bytes of the whole secret string (including `bdi_hs_`); header `X-Signature: sha256=<lowercase hex>`; window ±300 s; constant-time compare. The status endpoint (GET) does **not** need a signature.
5. File type is decided from the first bytes (magic bytes), never from the name. The stored file name keeps the caller's base name with the extension of the detected type.
6. Documents enter through `UploadDocumentCommand` with `SourceSystem = "RestApi"`.
7. Storage: in-memory stores when `Database:Provider` is `InMemory`; database tables when it is `PostgreSql` or `SqlServer`. No JSON-file storage.
8. Rate limits and the failed-authentication block are kept **in memory, per server instance**.
9. The admin API returns the endpoint as a **path** (`/api/v1/inbound/{publicId}`) plus `publicBaseUrl` from settings. The client shows `publicBaseUrl + path`, or `window.location.origin + path` when `publicBaseUrl` is empty.

---

## 2. Fixed values

Every number below is a constant in code (`ApiIntakeRules`) or a configuration default (`ApiIntakeOptions`). Use these names.

| Name | Value | Kind |
| --- | --- | --- |
| Name length | 3 to 100 characters, trimmed, unique per tenant (case-insensitive) | constant |
| Description length | 0 to 500 characters | constant |
| Max file size per source | 1 to 100 MB, default 50 | constant |
| Allowed IP ranges per source | 0 to 100 entries | constant |
| Public id | `src_` + 24 base62 characters | constant |
| API key | `bdi_` + 40 base62 characters | constant |
| HMAC secret | `bdi_hs_` + 40 base62 characters | constant |
| Base62 alphabet | `A–Z a–z 0–9` (62 characters) | constant |
| `externalReference` | 0 to 200 characters | constant |
| `Idempotency-Key` | 1 to 100 characters; remembered 7 days | constant |
| Signature window | 300 seconds | constant |
| Request log kept | 90 days | constant |
| Activity rows returned | at most 100 | constant |
| Max request body (Kestrel) | 101 MB (`105_906_176` bytes) | constant |
| Max pages per document | 500 (allowed 1–2000) | config `ApiIntake:MaxPagesPerDocument` |
| Per source per minute | 60 | config |
| Per source per day | 10 000 | config |
| Per tenant per minute | 300 | config |
| Failed-auth block | 20 failures from one IP in 5 minutes → blocked 15 minutes | config |
| Monthly page limit | 0 = unlimited | config `ApiIntake:Quota:MonthlyPageLimit` |
| Allow overage | false | config `ApiIntake:Quota:AllowOverage` |

---

## 3. How a request flows

~~~~text
Caller ──POST /api/v1/inbound/{publicId}  (multipart, X-Api-Key, [X-Timestamp, X-Signature], [Idempotency-Key])
  │
  ▼
InboundController            reads body bytes + form, resolves caller IP, calls InboundUploadService
  │
  ▼
InboundUploadService.UploadAsync   checks in this exact order, stops at the first failure:
   1  caller IP blocked after too many failed authentications ............ 429 RateLimited
   2  source with this public id exists ..................................... 401 ApiKeyInvalid
   3  caller IP inside the source's allowed ranges .......................... 403 IpNotAllowed
   4  X-Api-Key present ..................................................... 401 ApiKeyMissing
   5  X-Api-Key matches current key, or previous key inside grace period ... 401 ApiKeyInvalid
   6  signature (only when signing is on) ................................... 401 SignatureMissing / SignatureExpired / SignatureInvalid
   7  source enabled ........................................................ 403 SourceDisabled
   8  rate limits ........................................................... 429 RateLimited (+ Retry-After)
   9  monthly page limit not reached (unless overage allowed) .............. 403 QuotaExceeded
  10  Idempotency-Key ≤ 100 chars, externalReference ≤ 200 chars ............ 400 InvalidField
  11  1 to 20 files in field "file" ......................................... 400 FileMissing
  12  file size ≤ source max ................................................ 413 FileTooLarge
  13  content is PDF, JPG or PNG ............................................ 415 UnsupportedFileType
  14  idempotency: same key seen in 7 days → same file: replay 202; other file: 409 IdempotencyConflict
  15  page count readable ................................................... 422 FileUnreadable
  16  page count ≤ max pages ................................................ 422 PageLimitExceeded
  17  IMediator.Send(UploadDocumentCommand { SourceSystem = "RestApi" })
  18  write request log (Accepted), mark source received, save idempotency entry, quota audit
  │
  ▼
202 Accepted + Location + JSON { documentId, status:"Queued", externalReference, receivedAt, statusUrl }
~~~~

Every rejection after step 2 is written to the source's request log (Activity tab). Steps 2, 4, 5 and 6 also count as a failed authentication for the caller IP (step 1), and steps 3, 5 and 6 write an admin audit entry `API Request Rejected`.

---

## 5.10.1 Inbound API contract

#### 5.10.1 Contract for callers

**Upload:** `POST /api/v1/inbound/{publicId}`, `Content-Type: multipart/form-data`.

| Part | Name | Rule |
| --- | --- | --- |
| Header | `X-Api-Key` | Required. |
| Header | `X-Timestamp`, `X-Signature` | Required when the source has signing on (decision 4). |
| Header | `Idempotency-Key` | Optional, 1–100 characters. |
| Form field | `file` | Required, exactly one file. |
| Form field | `externalReference` | Optional, at most 200 characters. |

Success:

~~~~text
HTTP/1.1 202 Accepted
Location: /api/v1/inbound/{publicId}/documents/{documentId}
Content-Type: application/json

{"documentId":"8f0c2b7e-…","status":"Queued","externalReference":"INV-1001","receivedAt":"2026-11-27T10:15:00+00:00","statusUrl":"/api/v1/inbound/{publicId}/documents/{documentId}"}
~~~~

A replayed idempotent request returns the **same body** as the first time, status 202, header `Idempotent-Replay: true`.

**Status:** `GET /api/v1/inbound/{publicId}/documents/{documentId}` with `X-Api-Key` (no signature).

~~~~json
{
  "documentId": "8f0c2b7e-…",
  "status": "Completed",
  "stage": "Completed",
  "externalReference": "INV-1001",
  "receivedAt": "2026-11-27T10:15:00+00:00",
  "completedAt": "2026-11-27T10:16:12+00:00",
  "fields": [ … same items as GET /api/v1/documents/{id}/fields … ],
  "failure": null
}
~~~~

`status` is one of `Queued`, `Processing`, `InReview`, `Completed`, `Rejected`, `Failed`. `fields` is filled only when `status` is `Completed`. `failure` is `{ "code": "ProcessingFailed" | "RejectedInReview", "message": "…" }` only when `status` is `Failed` or `Rejected`.

**Errors:** `application/problem+json` with `title` = code, `code` = code, `detail`, `instance`, `correlationId`. Codes, statuses and `detail` texts are fixed:

| HTTP | code | detail (exact text) |
| --- | --- | --- |
| 400 | `FileMissing` | Send between 1 and 20 files in the form field "file". |
| 400 | `InvalidField` | externalReference can have at most 200 characters. — or — Idempotency-Key can have at most 100 characters. |
| 401 | `ApiKeyMissing` | The request could not be authenticated. |
| 401 | `ApiKeyInvalid` | The request could not be authenticated. |
| 401 | `SignatureMissing` | The request could not be authenticated. |
| 401 | `SignatureExpired` | The request could not be authenticated. |
| 401 | `SignatureInvalid` | The request could not be authenticated. |
| 403 | `IpNotAllowed` | Requests from this address are not allowed for this source. |
| 403 | `SourceDisabled` | This source is disabled. |
| 403 | `QuotaExceeded` | The monthly page limit has been reached. |
| 404 | `DocumentNotFound` | No document with this id was received through this source. (status endpoint only) |
| 409 | `IdempotencyConflict` | This Idempotency-Key was already used with a different file. |
| 413 | `FileTooLarge` | The file is larger than {max} MB. |
| 415 | `UnsupportedFileType` | Only PDF, JPG and PNG files are accepted. |
| 422 | `FileUnreadable` | The file is empty, damaged or password-protected. |
| 422 | `PageLimitExceeded` | The document has {pages} pages; the limit is {max}. |
| 429 | `RateLimited` | Too many requests. Wait and try again. (+ `Retry-After` header in seconds) |
| 503 | `ServiceUnavailable` | The document could not be stored. Try again with the same Idempotency-Key. |


# Implementation Log

| Task | Date | Change | Gates |
| --- | --- | --- | --- |
| S009E | 2026-11-27 | S-009E SRV-01..SRV-12 applied (migrations not generated) | build NOT RUN (no .NET SDK), unit NOT RUN, integration NOT RUN, lint NOT RUN |
| TASK-0002 | 2026-12-14 | Migrated to leaf-v3 header (ADO 273473) | Header, Implementation Log |
| IDP-0006 | 2026-12-16 | REST dispatcher sends POST only | unit PASS (known unrelated failures noted in PR) |
| SPEC-REVIEW | 2026-12-23 | Docs only: batch of up to 20 files per request, as in the code at 6f0fd84 | Tests NOT RUN |
