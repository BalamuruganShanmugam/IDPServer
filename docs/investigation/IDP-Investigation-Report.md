# IDP Server Investigation Report: Extraction and Review Workflow

**Scope:** read-only investigation. No product code was changed.
**Method:** source reading plus throwaway probes run against the real code. Every probe file was deleted afterwards (repo has 0 changed files).
**Evidence labels:** `[CODE]` read from source, `[PROBE]` observed by running the real code, `[NOT VERIFIED]` could not be checked here.

---

## 0. Limits of this investigation

1. **Syncfusion `DataExtractor` could not be exercised.** The sandbox lacks native libraries (`libdl`, then `libSkiaSharp`), so it threw `TypeInitializationException` before extracting anything. `[PROBE]`
   I therefore cannot state what `DataExtractor` returns for real documents. Findings about its output are marked `[NOT VERIFIED]`. The *error handling around it* is fully verified.
2. **The Syncfusion license key is empty** in `appsettings.json` (`"LicenseKey": ""`). Whether production sets it elsewhere is `[NOT VERIFIED]`.
3. The client request from the brief was reproduced exactly against the live API. Those results are `[PROBE]`.

---

## 1. Executive Summary

| Severity | Count |
|---|---|
| Critical | 3 |
| High | 4 |
| Medium | 5 |
| Low | 2 |

**Headline answers**

- **The Save Draft 400 is caused by `reviewAction`.** Confirmed by running the client's payload. `[PROBE]`
- **The server has no field-level "Validate" action.** Validation is implied by sending a field with its *unchanged value*. `[CODE]` `[PROBE]`
- **A real extraction failure is silent.** A bare `catch` hides the Syncfusion error and substitutes three metadata fields (file name, content type, file size). The pipeline then reports success. `[CODE]` `[PROBE]`

---

## 2. Architecture Discovery

### 2.1 Upload flow

| Stage | File | Class | Method | Purpose |
|---|---|---|---|---|
| Controller | `BoldIdp.Api/Controllers/Controllers.cs:115` | `DocumentsController` | `Upload` | Reads the form into memory, sends `UploadDocumentCommand` |
| Handler | `BoldIdp.Application/Documents.cs` (~290-390) | `UploadDocumentCommandHandler` | `Handle` | Validates, stores the file, saves `Document` and `DocumentProcessingJob` |
| Storage | `BoldIdp.Infrastructure/Infrastructure.cs` | `LocalDocumentStorageService` | `SaveAsync` | Writes the file to disk |
| Repository | `Repositories/InMemory/InMemoryDocumentRepository.cs` | `InMemoryDocumentRepository` | `SaveAsync` | `ConcurrentDictionary` |
| Queue | `Documents.cs:385` | handler | `QueueAsync(job.JobId)` | Puts the job id on an in-memory channel |
| Queue impl | `Queues/InMemory/InMemoryBackgroundJobQueue.cs` | `InMemoryBackgroundJobQueue` | `QueueAsync` / `DequeueAsync` | Unbounded `Channel<Guid>` |
| Worker | `Processing/BackgroundDocumentProcessor.cs:121-137` | `BackgroundDocumentProcessor` | `ExecuteAsync` | Dequeues and runs one job at a time |

### 2.2 Processing flow (actual call order, `BackgroundDocumentProcessor.ProcessDocumentAsync`)

```
Dequeue job
-> ResolveLegacyDocumentAsync          (creates a DocumentContext copy)
-> Read file bytes from storage
-> OCR      : SyncfusionOcrProvider.ProcessAsync
-> Extract  : SyncfusionDocumentExtractionProvider.ProcessAsync   (single call)
-> Classify : RuleBasedClassificationEngine.Classify              (over the normalized result)
-> Schema   : DocumentSchemaResolver.Resolve
-> Persist  : ExtractionStorageService.SaveExtractionAsync
-> Review   : ReviewRecordService.EnsureReviewAsync -> CreateReviewCommand
-> Status   : document -> ReviewRequired
```

OCR runs **before** extraction, but extraction does not use its output unless `DataExtractor` fails (see IDP-EX-001).

### 2.3 Review flow

```
GET  /reviews/{id}/workspace   ReviewWorkspace.cs  builds fields from the Review aggregate
POST /reviews/{id}/lock        ReviewsController:157
POST /reviews/{id}/draft       ReviewsController:191 -> SaveReviewDraftCommand -> Review.SaveDraft
POST /reviews/{id}/approve     ReviewsController:212 -> ApproveReviewCommandHandler -> Review.Approve
POST /reviews/{id}/reject      ReviewsController:232 -> RejectReviewCommandHandler  -> Review.Reject
```

---

## 3. Extraction Pipeline Analysis

### 3.1 Classification
- Rule-based, deterministic, no I/O. It scores each package's keywords, example phrases, regexes and classification fields and picks the winner above a threshold. `[CODE]` `ClassificationEngine.cs`
- **No match returns `Unknown`** with confidence 0 and the fallback schema "Document Classifier". `[CODE]`
- **Classification never stops extraction.** Extraction runs *before* classification. A classification exception is caught, logged as a warning, an audit event is written, and processing continues as `Unknown`. `[CODE]` `BackgroundDocumentProcessor.cs` (~197-213)
- Threshold: `max(package threshold, ClassificationOptions.MinConfidence = 0.5)`. `[CODE]`
- **Conclusion:** classification cannot cause missing fields. It can only make the document `Unknown`.

### 3.2 Syncfusion extraction
`SyncfusionDocumentExtractionProvider.ProcessAsync` (`Infrastructure.cs:291-323`):

```csharp
try {
    using var input = new MemoryStream(document.ContentBytes, writable: false);
    var extractor = new DataExtractor { EnableFormDetection = false, EnableTableDetection = true };
    extractor.OCRProcessor = new OCRProcessor { ImageEnhancementMode = None };
    extractor.ConfidenceThreshold = 0.2f;
    var rawJson = extractor.ExtractDataAsJson(input);
    if (!string.IsNullOrWhiteSpace(rawJson)) return NormalizeExtractionPayload(...);
}
catch { /* Fall through to OCR/text fallback. */ }

var ocrResult = await _ocrProvider.ProcessAsync(document, ct);
return BuildFallbackExtraction(document, ocrResult.RawText);
```

- The **bare `catch`** swallows every error: missing native libraries, bad file, unlicensed Syncfusion, corrupt PDF. Nothing is logged. `[CODE]`
- **The fallback "OCR" is not OCR.** `SyncfusionOcrProvider.BuildOcrText` (`Infrastructure.cs:205-262`) returns the file name, content type, size, and a text preview only if the bytes look like plain text. It never calls an OCR engine. `[CODE]`
- **Fallback result** for any binary file: exactly three fields: `File`, `Content type`, `Size`. `[PROBE]`

### 3.3 Fallback behaviour, observed `[PROBE]`

| Input | Fields returned | Source |
|---|---|---|
| Real PDF with "Invoice Number: INV-1001 ..." | 3 | `OCRTextFallback` (File, Content type, Size) |
| Real PDF, free text | 3 | same |
| Garbage bytes named `.pdf` | 3 | same |
| Empty bytes | 3 | same |
| Plain `.txt` with "Claim Number: C-1" | 5 | adds the 2 real fields |

All sit at confidence 0.75 and look like a normal successful extraction. In this sandbox the real PDF failed inside `DataExtractor` (missing native libraries), so its result equals the garbage-input result. In production, a licensing or library problem would behave identically.

### 3.4 Layout field extractor `[PROBE]`
When `DataExtractor` *does* return JSON, `SyncfusionLayoutFieldExtractor` turns it into fields (`SyncfusionLayoutFieldExtractor.cs:47, 234-244`):

| JSON shape | Fields produced |
|---|---|
| `Text` object with lines like `Label: value` | 1 per line |
| `Text` with no colon (`Invoice Number INV-1`) | **0** |
| Label and value in **separate** text objects | **0** |
| `Table` object with label/value cells | **0** |
| `Header` / `Footer` object | **0** |

A layout-extracted document only yields fields where the text contains a `Label: value` line inside a `Text` object. Whether this loses data from *real* Syncfusion JSON depends on its real output, which is `[NOT VERIFIED]`.

### 3.5 Confidence threshold handling
- `DataExtractor.ConfidenceThreshold = 0.2f` is passed to Syncfusion, which filters on its side. `[CODE]`
- Our code has **no field-dropping confidence filter**. Low confidence only affects review status. `[CODE]`
- If the Syncfusion payload carries no confidence value, the layout extractor sets **1.0** (`SyncfusionLayoutFieldExtractor.cs:137`). `[PROBE]` L7. Those fields then start as `Validated` (see 4.3).

### 3.6 Is an empty result treated as success?
**Yes.** An empty `DataExtractor` result never reaches the pipeline as empty:
- null/blank JSON -> fallback -> 3 metadata fields.
- JSON with no usable text -> `NormalizeBusinessFields` returns empty -> falls back to parsing the file name -> still returns something.
- The only audit trail is `ExtractionCompleted` with a `fieldCount`. There is no "empty" or "fallback used" marker. `[CODE]` `BackgroundDocumentProcessor.cs:190`

---

## 4. Data Mapping and Persistence

### 4.1 Mapping chain
```
DataExtractor JSON -> ExtractedField                    (Infrastructure.cs NormalizeBusinessFields)
 -> ExtractionResult.DetailedFields
 -> DocumentExtraction + DocumentExtractionField        (ExtractionPersistenceMapper.ToDocumentExtraction, Domain.cs:503)
 -> ExtractedFieldDto in ExtractionCompletedEvent       (ReviewRecordService.ToEvent)
 -> Review.OriginalFields (cloned snapshot)             (Review.Create)
 -> ReviewWorkspaceFieldDto                             (ReviewWorkspace.ToField)
```

### 4.2 Where fields can be dropped

| Location | What it does | Effect |
|---|---|---|
| `Infrastructure.cs:598` `NormalizeBusinessFields` | drops empty names/values; **`GroupBy(Name)` keeps one field per name** (highest confidence) | Repeated labels collapse. `[CODE]` |
| `Infrastructure.cs` field-map builds | `GroupBy ... Last()` | last wins |
| `SyncfusionLayoutFieldExtractor.IsNoise` | drops names "Text", "Paragraph", "Image", "Drawing", "Title", "Header", "Footer", and name == value | Real fields with those labels are lost. `[CODE]` |

**Mapping verdict:** no layer replaces a collection with an empty one. The collapse-by-name behaviour is real but loses only *duplicate-named* fields.

### 4.3 Validation status comes from confidence, not review
`ExtractionPersistenceMapper.ToDocumentExtraction` (`Domain.cs:527`) and `ReviewRecordService.ToEvent`:
- `Validated` if confidence >= 0.80 (and no schema validation error), else `NeedsReview`; empty value -> `Missing`.
- Layout-extracted fields default to confidence 1.0, so they start `Validated`.
- Fallback fields are 0.75, so they start `NeedsReview` and block approval until a human touches each one (see 8.5).

### 4.4 In-memory persistence risks

| Risk | Evidence | Effect |
|---|---|---|
| **Everything is lost on restart** | all stores are `ConcurrentDictionary` / `Channel` | Jobs, documents, reviews, extractions vanish. `[CODE]` |
| **Queued jobs are never recovered** | `GetQueuedJobsAsync` has **no callers** | Nothing re-enqueues a job after restart. `[CODE]` |
| **Re-extraction can return the OLD extraction** | `GetByDocumentIdAsync` is `FirstOrDefault(x => x.DocumentId == id)` over an unordered dictionary (`ExtractionPersistence.cs:74`); each run creates a new `DocumentExtraction.Id`, so `SaveExtractionAsync` always inserts (`:172`) | `[PROBE]` R1: after two extractions for one document, the lookup returned the old one 11 of 20 times and the new one 9 of 20. |
| Shared object references | repositories return the stored instance | Concurrent edits are unsynchronised. `[CODE]` |
| Two parallel document stores | `Document` and `DocumentContext` are separate in-memory objects synced by hand | They can disagree. `[CODE]` |

R1 matters for re-extraction after "Reject + requires re-extraction": the reviewer may see the previous extraction.

### 4.5 The review stores a snapshot
`Review.Create` clones the extraction fields into `OriginalFields`. The review never re-reads the extraction store, so it always shows what existed at creation. `[CODE]`

---

## 5. Background Processing

- A single `BackgroundService` loop processes **one job at a time**. `[CODE]` `BackgroundDocumentProcessor.cs:121-137`
- `ProcessJobAsync` wraps `ProcessDocumentAsync` in `try/catch (Exception)`; the catch calls `MarkFailedAsync`, so a failure is **recorded** (status `Failed`, audit event, error log). `[CODE]`
- **Fire-and-forget:** none. A search for `Task.Run`, `async void` and discarded tasks found none in the pipeline. `[CODE]`
- **Weakness:** if `MarkFailedAsync` itself throws, the exception escapes `ExecuteAsync` and ends the hosted service. I found no `BackgroundServiceExceptionBehavior` override. `[NOT VERIFIED]` for the host configuration.
- A failed document is **not retried**; there is no job retry. `[CODE]`

### Exception handling sweep

| Location | Kind | Impact |
|---|---|---|
| **`Infrastructure.cs:316`** | bare `catch {}` around `DataExtractor` | **Critical.** Hides every extraction error. |
| `Infrastructure.cs:393` | bare `catch` around JSON parse in `NormalizeExtractionPayload` | A parse failure silently switches to text parsing or a single `RawResult` field. |
| `Infrastructure.cs:271`, `:576` | bare `catch` returning null | Low: text-preview helpers. |
| `MappingProfiles.cs:799` | bare `catch` returning null | Low: drops a field's location silently. |
| `ReviewLocking.cs:135` | bare `catch { Leave; throw; }` | Safe: rethrows. |
| `SyncfusionLicenseBootstrapper.cs:29,55,70` | bare `catch` | **Medium.** A license failure is silent. |
| `ReviewRecordService.cs:318,352` | `catch (Exception) when not cancelled` | Logged. |
| `BackgroundDocumentProcessor.cs:116,212` | logged and handled | OK. |
| Review event consumer / drain / retrier | logged, retried, dead-lettered | OK. |

---

## 6. Status Transitions

Legal moves (`Domain.cs:162`): `Uploaded -> {Processing, Failed}`, `Processing -> {Ready, ReviewRequired, Failed}`, `ReviewRequired -> {Completed, Rejected, Processing, Failed}`, `Ready -> {Completed, Failed}`, `Rejected -> {Processing}`, `Completed -> {Archived}`, `Failed -> {Processing}`. Moves to `Ready`, `ReviewRequired` and `Completed` require DocumentType, ClassificationConfidence, SchemaName and SchemaVersion. `[CODE]`

**Scenario A: `Status = Review`, `Fields = Empty`.** Mostly no. The fallback always adds three metadata fields, so a review is never truly empty. `[PROBE]` P10 shows the API *would* approve a review with zero fields if one existed. The realistic bad case is a review holding **only metadata fields**.

**Scenario B: `Status = Completed`, extraction failed. Yes.** Extraction failure is invisible (IDP-EX-001), so a review is created and a reviewer can approve the metadata fields. The document then moves to `Completed`.

**Scenario C: status updated before persistence. Partly.** `UpdateStateAsync` sets `Processing` / `ExtractionProcessing` before extraction runs, and the extraction is saved later. A stop in between leaves a `Processing` document with no extraction. The final `ReviewRequired` transition happens after persistence and review creation, so `ReviewRequired` without a review is prevented. `[CODE]`

---

## 7. API Investigation

- `GET /documents/{id}/extraction` -> `GetDocumentExtractionQueryHandler` (`Documents.cs:715-740`) reads `GetByDocumentIdAsync`, else falls back to `document.ExtractionResult`. Because of R1 it can return the older extraction for a re-processed document.
- The review UI reads `GET /reviews/{id}/workspace`, built from the `Review` snapshot, not the extraction store.
- I found no response-shaping code that filters fields out. `[CODE]`
- **Verdict:** extraction data does not "exist internally and disappear in the response". The missing-field problem happens at *extraction time*.

---

## 8. Review Workflow Investigation

### 8.1 Save Draft contract `[CODE]`
`POST /api/v1/reviews/{id}/draft`:

```csharp
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveReviewDraftRequest(IReadOnlyList<ModifiedFieldDto>? ModifiedFields, string? Notes, string? RowVersion, Guid? CorrelationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModifiedFieldDto(Guid FieldId, string? FieldValue, LocationMetadata? LocationMetadata = null);
```
(`ReviewContracts.cs:32-41`). Allowed field properties: `fieldId`, `fieldValue`, `locationMetadata`. **Any other property is rejected.** The same rule applies to Approve, Reject, Assign and Reassign.

### 8.2 Is `reviewAction` causing the 400? **YES.** `[PROBE]`

| Probe | Request | Result |
|---|---|---|
| X1 | field with `reviewAction:"Validate"` **and** `locationMetadata:{}` | **400**: `[body] InvalidValue` + `[$.modifiedFields[0].reviewAction] InvalidValue` |
| X2 | `reviewAction` only | **400**: same two errors |
| X3 | `locationMetadata:{}` only | **400**: `pageNumber >= 1`, `width > 0`, `height > 0` |
| X4 | **Approve** body with `reviewAction` | **400**: same as X1 |
| C | `fieldId` + `fieldValue` only | **200** |

Failure path: `System.Text.Json` meets an unknown member -> model binding fails -> `InvalidModelStateResponseFactory` (`Program.cs:31-46`) builds a problem+json 400 with `field:"body"`, `code:"InvalidValue"`, message "The value is not valid." The client's `{"error":"InvalidValue","field":"body"}` matches this shape.

**Second, independent cause:** an empty `locationMetadata: {}` also fails (X3). `LocationMetadata` is a record whose numbers default to 0, and the validator requires `pageNumber >= 1`, `width > 0`, `height > 0` (`ReviewRequestValidators.cs:63-68`).

### 8.3 Field validation state: **PARTIAL** `[CODE]` `[PROBE]`
- The server **has** per-field status `Validated`, `NeedsReview`, `Missing`, `Modified` (`ReviewEnums.cs:13`), stored in `Review.DraftData` and returned as `validationStatus` plus a derived `reviewState` (`AutoAccepted`, `NeedsReview`, `Validated`, `Corrected`).
- The server has **no "validate this field" action**. The status is derived: a field sent in `modifiedFields` with the **same value as the original** becomes `Validated`, otherwise `Modified` (`Review.cs:597`).
- `ReviewAction` / `reviewAction` appears **nowhere** in the source. `[CODE]`
- `UpdateValidationStatusAsync` exists on the extraction repository (`ExtractionPersistence.cs:122`) but has **no callers**. `[CODE]`

### 8.4 Behaviour matrix `[PROBE]`

| # | Scenario | Result |
|---|---|---|
| P1 | Approve with a field left `NeedsReview` and untouched | **422** "required fields are unresolved" |
| P2/P3 | Draft with the field's **original value**, then reload | 200; reload shows `Validated / Validated` |
| P4 | Approve after that draft | **200** |
| P6 | Approve with the field in the approve body, no draft | **200** |
| P5 | Approve using a **stale** `rowVersion` after a draft | **409** concurrency conflict |
| P7/P8 | Correct a field, then re-send its **original** value | `Modified` -> **`NeedsReview`** (a revert un-validates it) |
| P9 | Approve after that revert | **422** |
| N1 | `modifiedFields:[{fieldId}]` with `fieldValue` omitted | 200, but the value is **erased** and marked `Modified / Corrected` |
| P10 | Approve a review with zero fields | 200 |
| P11 | Reject with no draft | **200** |

### 8.5 Approval rule `[CODE]` `Review.cs:373-390`
Approval is blocked (422) when any of these hold:
1. A **required** field (from the schema service) has an empty value or status `NeedsReview` / `Missing`.
2. A required field the schema demands is absent from the review.
3. **Any** field, required or not, still has status `NeedsReview`.

Rule 3 matters most: every low-confidence field must be touched by a human. Approval depends on **stored field status**, not on request flags. Mitigating fact: `IExtractionSchemaService` is currently a **placeholder returning `null`** (`DefaultReviewCreationProviders.cs:14`), so rules 1 and 2 are inactive and only rule 3 applies. `[CODE]`

### 8.6 "User validates all fields; UI shows 0 remaining; server stores nothing; Approve"
If the client's Validate is UI-only (or Save Draft returned 400), the stored statuses stay `NeedsReview`. Approve then returns **422** (P1) unless the same approve request carries every field in `modifiedFields` (P6).
**Answer: B) Fail**, for any document with at least one `NeedsReview` field. Documents whose fields are all auto-`Validated` (confidence >= 0.80) approve fine.

### 8.7 Reload behaviour
`Validate -> Save Draft -> Reload`: **survives** if Save Draft succeeded (P2/P3). It does **not** survive if the draft was rejected with 400. A later **revert to the original value un-validates** a field (P8). `[PROBE]`

### 8.8 Approve and Reject dependencies on Save Draft
- **Server side:** neither requires a prior Save Draft. Approve works with fields in its own body (P6); Reject works with no draft (P11). `[PROBE]`
- **Client side:** if the UI calls Save Draft first and aborts on its 400, Approve and Reject never run. That coupling is in the client. `[NOT VERIFIED]` (client code is not in this repo)
- Approve also takes `modifiedFields`, so `reviewAction` would make **Approve itself return 400** (X4). A client that skips Save Draft but still sends `reviewAction` still fails.
- Both need the **latest `rowVersion`**. A successful draft changes it, so reusing the old one gives **409** (P5).
- Reject also requires `reason` **and** `notes` (X5: missing `notes` -> 400).

### 8.9 Client / server contract gaps

| Area | Client assumption | Server reality | Impact |
|---|---|---|---|
| `reviewAction` | Accepted on modified fields | **Rejected** (unmapped member disallowed) `[PROBE]` | Every Save Draft with it returns 400 |
| Validate persistence | Server records "Validated" | Only by sending the field with its **original value**; no explicit action | Client Validate is lost unless mapped to that rule |
| Approval validation | Depends on the UI counter | Depends on **stored** status of every field | UI says 0 remaining, server says 422 |
| Draft save contract | Free-form field object | Strict: `fieldId`, `fieldValue`, `locationMetadata` only; region must be complete | 400 on extra or partial properties |
| Review status storage | Client tracks status | Server derives status per save; reverting un-validates | Can silently undo a validation |
| Omitted `fieldValue` | "Just confirm the field" | Treated as **empty value** | Data loss (N1) |

---

## 9. Logging and Observability

| Event | Logged? | Evidence |
|---|---|---|
| Upload start / complete | **No** | `UploadDocumentCommandHandler` has no logger |
| Job queued | No | same |
| Processing started | Yes | `BackgroundDocumentProcessor.cs` |
| OCR start / complete | Yes | same |
| Extraction start / complete | Start yes; complete is audit-only with `fieldCount` | `:190` |
| **Empty or fallback extraction** | **No** | no check anywhere |
| **Syncfusion exception** | **No** | bare `catch` |
| Classification start / complete / failure | Yes | `:197-250` |
| Review creation | Yes | `ReviewRecordService.cs` |
| Save Draft / Approve / Reject | **No application logs** (audit trail only) | 0 `_logger` in `ReviewDraftCommands.cs`, `ReviewDecisionCommands.cs`, `ReviewLocking.cs` |
| Rejected request bodies (400) | No | binding fails before the handlers |
| Unhandled review errors | Yes | `ReviewProblemDetailsMiddleware.cs:45` |
| Processing failures | Yes | `MarkFailedAsync` |

---

## 10. Root Cause Findings

### IDP-EX-001: Silent fallback hides every extraction failure
- **Severity:** Critical · **Probability:** Very High
- **File / Class / Method:** `src/BoldIdp.Infrastructure/Infrastructure.cs:316` · `SyncfusionDocumentExtractionProvider` · `ProcessAsync`
- **Root cause:** a bare `catch` wraps `DataExtractor`. Any failure falls through to `BuildFallbackExtraction`, which returns file name, content type and size at confidence 0.75. The pipeline cannot tell success from failure.
- **Evidence:** `catch { // Fall through to OCR/text fallback. }` then `return BuildFallbackExtraction(document, ocrResult.RawText);`. `[PROBE]`: garbage, empty and real-PDF inputs all returned the same 3 metadata fields.
- **Failure scenario:** a missing native library, an unlicensed Syncfusion, or a corrupt file produces a review with only metadata fields and no error anywhere.
- **Fix:** catch specific exceptions, log with the document id, record a failure or a `FallbackUsed` flag, and fail or flag the job instead of fabricating fields.

### IDP-EX-002: The "OCR" fallback does no OCR
- **Severity:** Critical · **Probability:** High
- **File / Class / Method:** `Infrastructure.cs:205-262` · `SyncfusionOcrProvider` · `BuildOcrText`
- **Root cause:** it returns file name, content type, size and a text preview only for plain-text bytes. Scanned PDFs and images yield nothing.
- **Evidence:** no call to `OCRProcessor` in this class.
- **Fix:** run the real `OCRProcessor` in the fallback, or fail loudly when it cannot.

### IDP-EX-003: Fallback or empty extraction is reported as success
- **Severity:** Critical · **Probability:** High
- **File / Method:** `BackgroundDocumentProcessor.cs:187-190` · `ProcessDocumentAsync`
- **Root cause:** the processor records `ExtractionCompleted` with a field count and moves on. It never checks for zero real fields or for the fallback source.
- **Fix:** treat "only metadata or fallback fields" as an extraction failure or an explicit low-quality flag, and route accordingly.

### IDP-RV-001: `reviewAction` rejected, so Save Draft and Approve return 400
- **Severity:** High · **Probability:** Very High
- **File / Class:** `BoldIdp.Application/Reviews/Contracts/ReviewContracts.cs:32-33` · `ModifiedFieldDto`
- **Root cause:** `[JsonUnmappedMemberHandling(Disallow)]` and no `ReviewAction` property.
- **Evidence:** `[PROBE]` X1, X2, X4 all return 400 with `[$.modifiedFields[0].reviewAction] InvalidValue`.
- **Fix (decision needed):** either add an explicit, validated `reviewAction` to the contract and persist it, or have the client drop it. Do not simply relax `Disallow`.

### IDP-RV-002: No explicit Validate action; validation is implicit and fragile
- **Severity:** High · **Probability:** High
- **File / Method:** `Review.cs:292-300, 597` · `SaveDraft`, `BuildEffective`
- **Root cause:** a field becomes `Validated` only when re-sent with its unchanged value, and re-sending the original after a correction **reverts it to `NeedsReview`**.
- **Evidence:** `[PROBE]` P7/P8.
- **Fix:** add an explicit confirm operation with a stable status that does not depend on value comparison.

### IDP-RV-003: Approval blocked by any untouched `NeedsReview` field
- **Severity:** High · **Probability:** High
- **File / Method:** `Review.cs:387-389` · `FindUnresolvedRequiredFields`
- **Root cause:** rule 3 blocks approval for every `NeedsReview` field, required or not.
- **Evidence:** `[PROBE]` P1 returns 422.
- **Failure scenario:** the UI shows "0 remaining" from local state while the server still holds `NeedsReview`.
- **Fix:** have the UI use the server's `summary.issueCount`, or document the rule as the contract.

### IDP-RV-004: Omitted `fieldValue` erases the field
- **Severity:** High · **Probability:** Medium
- **File / Method:** `ReviewDraftCommands.cs:22` · `ReviewFieldChangeMapper.ToChanges`
- **Root cause:** `f.FieldValue ?? string.Empty`. A "confirm" sent without `fieldValue` becomes an empty correction.
- **Evidence:** `[PROBE]` N1: HTTP 200, value empty, status `Modified / Corrected`.
- **Fix:** reject a null `fieldValue`, or treat null as "keep the current value".

### IDP-RV-005: Empty `locationMetadata` fails validation with a misleading message
- **Severity:** Medium · **Probability:** High
- **File:** `ReviewRequestValidators.cs:63-68`
- **Evidence:** `[PROBE]` X3. The error names `pageNumber`, `width`, `height`, not the real cause (an empty object).
- **Fix:** treat an all-default region as "not provided", or give a clearer message.

### IDP-EX-004: Re-extraction can return the stale extraction
- **Severity:** Medium · **Probability:** Medium
- **File / Method:** `ExtractionPersistence.cs:74, 172` · `GetByDocumentIdAsync`, `SaveExtractionAsync`
- **Root cause:** each run creates a new `DocumentExtraction.Id`, so it is always inserted, and the lookup takes an arbitrary first match.
- **Evidence:** `[PROBE]` R1: 11 old / 9 new in 20 trials.
- **Fix:** key by document id and replace, or order by `ExtractedAtUtc` descending.

### IDP-EX-005: Layout extractor only recognises `Label: value` text lines
- **Severity:** Medium · **Probability:** `[NOT VERIFIED]` against real Syncfusion output
- **File:** `SyncfusionLayoutFieldExtractor.cs:47, 234-244`
- **Evidence:** `[PROBE]` L2-L5: no colon, split label/value, tables and headers all give 0 fields.
- **Fix:** capture real `DataExtractor` JSON for sample documents and extend the extractor (tables, key/value pairs) to match.

### IDP-EX-006: Duplicate field names collapse
- **Severity:** Medium · **Probability:** Medium
- **File / Method:** `Infrastructure.cs:598` · `NormalizeBusinessFields`
- **Root cause:** `GroupBy(Name)` keeps one field per name. Repeated labels (line items, two dates) keep one value.
- **Fix:** keep repeated fields, or key them by occurrence.

### IDP-BG-001: Worker can die if the failure handler throws
- **Severity:** Medium · **Probability:** Low
- **File:** `BackgroundDocumentProcessor.cs:111-118, 136`
- **Root cause:** `MarkFailedAsync` runs inside a `catch`; if it throws, `ExecuteAsync` has no outer guard.
- **Fix:** wrap the loop body in a try/catch that logs and continues.

### IDP-OP-001: Queued jobs are not recovered after a restart
- **Severity:** Medium · **Probability:** High (every restart)
- **File:** `IProcessingJobRepository.GetQueuedJobsAsync` has **no callers**.
- **Fix:** re-enqueue queued jobs at startup (moot until persistence is durable).

### IDP-CF-001: Syncfusion license key empty and registration failure silent
- **Severity:** Low · **Probability:** `[NOT VERIFIED]` for production
- **File:** `appsettings.json:30`, `SyncfusionLicenseBootstrapper.cs:29,55,70`
- **Fix:** log a warning when the key is blank or registration fails.

### IDP-OB-001: Missing logs on upload and review actions
- **Severity:** Low · **Probability:** Certain
- **Fix:** add structured logs for upload, draft, approve and reject, and for rejected request bodies.

---

## 11. Pipeline Coverage Matrix

| Stage | Working | Issue found | Evidence |
|---|---|---|---|
| Upload | Yes | No logging | `Documents.cs` |
| Queue | Yes | Lost on restart, never recovered | `GetQueuedJobsAsync` unused |
| OCR | **No** (metadata only) | IDP-EX-002 | `Infrastructure.cs:205` |
| Extraction | **Partial** | IDP-EX-001/003/005/006 | `Infrastructure.cs:291` |
| Classification | Yes | Cannot block extraction | `ClassificationEngine.cs` |
| Mapping | Yes | Duplicate-name collapse | `Infrastructure.cs:598` |
| Persistence | Partial | Stale-extraction lookup | `ExtractionPersistence.cs:74` |
| Review creation | Yes | Created even for fallback data | `BackgroundDocumentProcessor.cs:285` |
| API response | Yes | None found | `Documents.cs:715` |
| Save Draft | **Fails** with `reviewAction` | IDP-RV-001/004/005 | probes X1-X3, N1 |
| Approve | Works if fields resolved | IDP-RV-003 | probe P1 |
| Reject | Works | none | probe P11 |

## 12. Client / Server Contract Validation Matrix

| Area | Client expected | Server supports | Result |
|---|---|---|---|
| `reviewAction` on a field | Yes | No | **Fail** (400) |
| `locationMetadata: {}` | Optional | Must be complete if present | Fail when empty |
| Omit `fieldValue` to confirm | Confirm | Erases the value | **Fail** (data loss) |
| Validate persisted | Yes | Implicitly, by original value | Partial |
| Validate survives reload | Yes | Yes, if the save succeeded | Pass |
| Approve without prior draft | Yes | Yes (with fields in body) | Pass |
| Reject without prior draft | Yes | Yes | Pass |
| Approve with local-only validation | Succeeds | 422 | **Fail** |
| `rowVersion` | Latest value | Latest value, else 409 | Pass if refreshed |
| Reject `notes` | Optional | Required | Fail if omitted |

---

## 13. Top 10 Root Causes (likelihood, impact, visibility, production risk)

1. **IDP-EX-001** Bare `catch` around `DataExtractor` replaces real extraction with 3 metadata fields.
2. **IDP-EX-002** The fallback "OCR" performs no OCR.
3. **IDP-EX-003** The pipeline treats fallback or empty extraction as success.
4. **IDP-RV-001** `reviewAction` rejected, so Save Draft and Approve return 400.
5. **IDP-RV-003** Approval blocked by untouched `NeedsReview` fields while the UI shows 0 remaining.
6. **IDP-RV-002** Validation is implicit, and a revert silently un-validates.
7. **IDP-RV-004** Omitted `fieldValue` erases data.
8. **IDP-EX-004** Stale extraction returned after re-extraction.
9. **IDP-EX-005** The layout extractor recognises only `Label: value` lines `[NOT VERIFIED]`.
10. **IDP-OP-001** Queued jobs lost on restart.

---

## 14. Final Conclusions

1. **Why are most documents not extracting fields?** When `DataExtractor` throws or returns nothing, a bare `catch` swaps in a fake extraction of file name, content type and size, and the pipeline reports success. The same path also hides licensing and native-library problems. I could not confirm which of those hits production.
2. **Primary root cause:** IDP-EX-001, supported by IDP-EX-002 and IDP-EX-003.
3. **Where is the issue?** Primarily **Extraction** (provider error handling and fallback), with a secondary layout-parsing limit. **Not** Classification (it cannot stop extraction), **not** the mapping or API layers (no data loss found there). Persistence matters only on re-extraction.
4. **Is `reviewAction` responsible for the Save Draft 400?** **Yes.** Reproduced on the live API. An empty `locationMetadata:{}` is a second, separate cause.
5. **Does the server support field validation persistence?** **Partial.** It persists per-field status and it survives reload, but only through the implicit "same value as original" rule, with no explicit action, and a revert undoes it.
6. **Can approved documents fail because UI and server disagree?** **Yes.** Approve returns 422 when any field is still `NeedsReview` on the server, even if the UI shows 0 remaining. Approve also returns 400 if its body carries `reviewAction`.
7. **Fix first:**
   1. Stop swallowing Syncfusion errors; log and surface them (IDP-EX-001).
   2. Flag or fail fallback-only extractions (IDP-EX-003).
   3. Agree the `reviewAction` contract with the client (IDP-RV-001).
   4. Have the UI read `summary.issueCount` from the server (IDP-RV-003).
   5. Reject or ignore a null `fieldValue` (IDP-RV-004).
8. **Required for enterprise-grade reliability:** durable persistence and job recovery; real OCR; extraction quality scoring with a "needs re-extraction" outcome; an explicit field-validate API; a deterministic "latest extraction" lookup; structured logging and metrics across upload, extraction and review; a startup check for the Syncfusion license and native dependencies; and a captured-sample test suite for real `DataExtractor` output.

---

## Appendix: What I could not verify
- Real `DataExtractor` output (native libraries missing in the sandbox).
- Production Syncfusion license configuration and `BackgroundServiceExceptionBehavior`.
- Client behaviour (Save Draft before Approve/Reject is a client concern; client code is not in this repo).
- Whether the production `IExtractionSchemaService` is still the placeholder.
