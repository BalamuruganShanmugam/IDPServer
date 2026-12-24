# S-004R Master Enterprise Review Experience Specification

**Specification ID:** S-004R  
**Title:** Master Enterprise Review Experience (Human Validation Center)  
**Version:** 2.0  
**Status:** Active  
**Date:** October 22, 2026  
**Audience:** Backend API, Frontend UI, QA, Security, Operations  

**Revision note (2.0):** Normalized in place for server implementation readiness. Business intent and acceptance criteria of v1.0 are preserved. Changes: reuse of the existing extraction field contract; `locationMetadata` as the sole bounding-region model; ReviewStatus separated from field ValidationStatus; Review Reason framework; Review Workspace, Save Draft and Locking APIs; CQRS, persistence and OpenAPI-readiness sections; collaboration concepts moved to Future Enhancements.

---

## Executive Summary

The **Enterprise Review Experience** (S-004R) defines the **Human Validation Center** of the Bold IDP platform: the server-side capability that lets a reviewer verify, correct, approve or reject the output of document extraction. It covers API contracts, the Review aggregate, state machine, queues, review locking, audit, CQRS and persistence design.

**Key Capabilities:**
- Review queues: Needs Review, In Review, Approved, Rejected
- Review reasons, validation issues and confidence verification
- Field selection driving PDF navigation and highlight rendering (via `locationMetadata`)
- Save Draft, Approve, Reject
- Assignment / reassignment
- Pessimistic review locking with expiry
- Field-level audit trail
- Role-based access control and tenant isolation

**Non-goals (V1):** The review is a validation center, not a collaboration platform. See [Section 14 Future Enhancements](#14-future-enhancements).

---

## 1. Core Concepts and Shared Contracts

### 1.1 Reuse of the Extraction Field Contract

The review workspace **reuses the existing extraction result field model**. No separate `ReviewField` contract exists. The workspace returns extraction fields exactly as exposed by the extraction APIs (S-002R), and the review only adds workflow state around them.

**ExtractionField (existing contract, referenced not redefined):**

| Property | Type | Description |
|----------|------|-------------|
| fieldId | guid | Stable identifier of the field within the extraction result |
| fieldName | string | Field name (e.g. `InvoiceNumber`) |
| fieldValue | string \| null | Current value (extracted, or reviewer-modified in draft) |
| confidence | number (0–1) | Extraction confidence |
| source | string | Origin of the value (e.g. `SmartExtractor`, `Reviewer`) |
| pageNumber | int \| null | 1-based page on which the field is located |
| validationStatus | FieldValidationStatus | See 1.3 |
| locationMetadata | LocationMetadata \| null | See 1.2 |

Review-specific additions are **not** added to this shape. Original-vs-current values are tracked by the persistence layer (Section 9) and surfaced in audit (Section 8), not by a second field contract.

### 1.2 Canonical Bounding Region: `locationMetadata`

`locationMetadata` is the **sole canonical** representation of a field's bounding region. The variants `boundingBoxReference`, `metadata.locationMetadata` and `metadata.boundingBoxReference` are **deprecated and must not appear** in any review request or response. Servers that read legacy extraction data must normalize it into `locationMetadata` at the extraction-to-review boundary.

| Property | Type | Required | Description |
|----------|------|----------|-------------|
| PageNumber | int | Yes | 1-based page index |
| X | number | Yes | Left edge of the region |
| Y | number | Yes | Top edge of the region |
| Width | number | Yes | Region width (> 0) |
| Height | number | Yes | Region height (> 0) |

JSON uses camelCase (`pageNumber`, `x`, `y`, `width`, `height`). Coordinates are in the same unit and origin as emitted by the extraction engine; the unit (`points` or `normalized`) is declared once per document in `viewer.coordinateUnit` of the workspace response, so the client never has to guess.

**Purpose.** `locationMetadata` is what links the field list to the document:

```
Field Selection
      ↓
PDF Navigation   (viewer jumps to locationMetadata.pageNumber)
      ↓
Highlight Rendering   (Syncfusion PDF Viewer draws a rectangle at x, y, width, height)
```

Rules:
- A field with `locationMetadata = null` (typically `Missing`) is still listed; selecting it navigates to `pageNumber` if known, else renders no highlight.
- `locationMetadata.pageNumber` must equal the field's `pageNumber` when both are present.
- A reviewer-modified value keeps its original `locationMetadata` unless the client explicitly supplies a new one in a draft (e.g. re-drawn region).

### 1.3 Status Models (Independent Concepts)

**Review Status** — document-level, **drives workflow** (queues, transitions, locking).

| Value | Meaning |
|-------|---------|
| NeedsReview | Review created; awaiting a reviewer to start |
| InReview | A reviewer has started; draft work may exist |
| Approved | Reviewer approved; terminal |
| Rejected | Reviewer rejected; terminal |

**Field Validation Status** — field-level, **drives field validation** display and counts. It is the existing `validationStatus` on the extraction field.

| Value | Meaning |
|-------|---------|
| Validated | Passes validation rules and confidence threshold, or confirmed by reviewer |
| NeedsReview | Low confidence or failed validation; reviewer attention required |
| Missing | Field with no value (required or optional); only a *required* `Missing` or `NeedsReview` field blocks approval (1.5) |
| Modified | Reviewer changed the value in this review |

The two are never conflated: a review in `InReview` contains fields in any validation status; a review reaches `Approved` only when no field is unresolved (Section 1.5). A field still `NeedsReview` blocks approval whether it is required or optional; an optional field that is `Missing` does not block approval; a required field must be `Validated` or `Modified`.

**Field review state (`reviewState`).** The workspace returns a derived, read-only `reviewState` per field so the client can show the field-level review lifecycle. It adds no stored column; it is computed from `validationStatus` and `source`:

| reviewState | Derivation |
|-------------|------------|
| AutoAccepted | `validationStatus = Validated` and `source` is not `Reviewer` (accepted by the confidence threshold, untouched) |
| NeedsReview | `validationStatus = NeedsReview` or `Missing` (human review required) |
| Validated | `validationStatus = Validated` and `source = Reviewer` (reviewer confirmed the value unchanged) |
| Corrected | `validationStatus = Modified` (reviewer changed the value) |

Who reviewed a field, when, and the before/after values are recorded by the `FieldModified` audit event (Section 8.3), not duplicated on the field.

### 1.4 Review Reason Framework

A review is created for a **primary Review Reason**; additional reasons may be recorded.

| Reason | Trigger |
|--------|---------|
| LowConfidence | One or more fields below the tenant confidence threshold, or overall confidence below threshold |
| MissingRequiredField | A required field has no value |
| ValidationError | A field fails a validation rule (format, checksum, cross-field) |
| ClassificationUncertain | Classification confidence below threshold or ambiguous candidate types |
| ManualReviewRequired | Policy or user forced review (document type rule, manual flag) |

**Review creation rules**
1. A review is created (status `NeedsReview`) when an extraction result completes and at least one reason applies. **V1 has no straight-through processing:** the document pipeline always requests a review for a successfully processed document, which adds `ManualReviewRequired` when no other reason applies, so every processed document has a review and appears in the queue. The evaluator still supports "no reason, no review" for callers that do not force a review.
2. Primary reason precedence (highest first): `ClassificationUncertain` > `MissingRequiredField` > `ValidationError` > `LowConfidence` > `ManualReviewRequired`. `ManualReviewRequired` is primary only when it is the sole reason. All applicable reasons are stored in `reasons[]`.
3. At most one active (`NeedsReview`/`InReview`) review per extraction result; re-extraction after rejection creates a new review.

**Queue routing** — Reason determines the default queue view and assignment pool: `ClassificationUncertain` → classification-skilled reviewers; `MissingRequiredField`/`ValidationError`/`LowConfidence` → general validation reviewers; `ManualReviewRequired` → reviewers per the policy that forced it.

**Analytics usage** — counts and mean resolution time by reason and document type; reason mix over time to tune thresholds; percentage of reviews where reviewer modified fields (extraction quality).

**Review filtering** — `reason` query filter on the queue (Section 2.1); multiple values allowed.

**Review prioritization** — Queue order is derived, not manually set: (1) reason weight (`ClassificationUncertain` and `MissingRequiredField` ahead of `ValidationError`, `LowConfidence`, `ManualReviewRequired`), (2) higher `issueCount` first, (3) older `createdAt` first. Manual `priority` overrides and SLA-tier queues are deferred (Section 14).


### 1.5 Required Field Resolution

**Authoritative source.** Required fields are defined by the **extraction schema/template** associated with the extraction result (`ExtractionId`). The extraction schema service owns required-field determination. The review module does **not** define, store or override which fields are required; it consumes the schema's required/optional designation when evaluating a review.

| Schema (example) | Field | Designation |
|------------------|-------|-------------|
| Invoice | InvoiceNumber | Required |
| Invoice | VendorName | Required |
| Invoice | DueDate | Optional |
| Claim | PolicyNumber | Required |
| Claim | ClaimNumber | Required |
| Claim | CustomerPhone | Optional |

**Evaluation.** Approval validation evaluates the *effective field set* (extracted fields overlaid with `DraftData`, plus any `modifiedFields` supplied on the approve request) against the assigned extraction schema.

**A required field is unresolved when any of the following is true:**
- `fieldValue` is null
- `fieldValue` is empty
- `validationStatus = Missing`
- `validationStatus = NeedsReview`

**An optional field is unresolved when** its `validationStatus = NeedsReview`. An optional field that is `Missing` or has no value is not unresolved.

**A required field is resolved only when** it has a value, is not `Missing` and is not `NeedsReview`, i.e. its `validationStatus` is `Validated` or `Modified`. Reviewer confirmation of an existing value sets `Validated`; a reviewer-supplied value sets `Modified`.

**Outcomes**
- At review creation, an unresolved required field adds `ReviewReason = MissingRequiredField` (Section 1.4) and the field's `validationStatus` is `Missing`.
- When the reviewer supplies a value, the field becomes `Modified` (Section 1.3) and is resolved. Confirming an existing value makes it `Validated` and resolved. A required field left `NeedsReview` stays unresolved.
- `NeedsReview` and `Missing` fields, required or optional, count toward `needsReviewFields`, `missingFields` and `issueCount` (Section 5). An optional `Missing` field affects metrics only; an optional `NeedsReview` field also blocks approval until it is validated or corrected.

**Rule:** a review cannot transition to `Approved` while any required field is unresolved **or any field is still `NeedsReview`**; approval returns 422 (Section 2.5, 2.11) and lists the unresolved fields. This is enforced on the server and never relies on the UI. An optional field that is `Missing` (or has no value) does not block approval, although it continues to contribute to `issueCount`, review metrics and summary statistics.

### 1.6 Extraction Completed Integration Contract

**Owner:** S-002R Extraction Pipeline (producer: Document Processing module; consumer: Review Experience module). Resolves decision D1.

Review Experience is initiated only by an `ExtractionCompletedEvent`. Reviews are never created directly by extraction components.

```csharp
public sealed record ExtractionCompletedEvent(
    Guid TenantId,
    Guid DocumentId,
    Guid ExtractionId,
    string DocumentType,
    decimal ClassificationConfidence,
    IReadOnlyCollection<ExtractedFieldDto> Fields,
    IReadOnlyCollection<ValidationErrorDto> ValidationErrors,
    bool ManualReviewRequired,
    DateTime CompletedAtUtc);
```

- **Delivery, Phase 1:** in-process application event (internal event dispatcher / publisher). **Phase 2:** may be bridged to a message bus (MassTransit, Azure Service Bus, RabbitMQ, Kafka) without changing the contract.
- The review module subscribes through an event subscriber that issues the internal `CreateReviewCommand` (Section 9.2). The subscriber depends on the event contract only, not on any transport.
- Confidence values use the 0.00-1.00 scale.

#### 1.6.1 ExtractionCompletedNotification (publication contract)

- **Envelope:** `ExtractionCompletedNotification(ExtractionCompletedEvent Event)` is the Phase 1 in-process MediatR `INotification` carrying the event. A future bus bridge publishes the same `ExtractionCompletedEvent` payload; only the envelope changes.
- **Producer:** Document Processing module (S-002R). It publishes once per completed extraction, after the extraction result and its fields are durably stored. It must populate `TenantId`, `DocumentId`, `ExtractionId`, `DocumentType`, `ClassificationConfidence` (0.00-1.00), `Fields` (stable `FieldId` per field), `ValidationErrors` (empty, not null), `ManualReviewRequired` and `CompletedAtUtc`.
- **Consumer:** Review Experience module only, through `ExtractionCompletedSubscriber`, which issues the internal `CreateReviewCommand`. The consumer never writes extraction data.
- **Lifecycle:** event published -> subscriber -> `CreateReviewCommand` -> reasons evaluated -> `Review` created in `NeedsReview` and `ReviewCreated` raised; or no reason -> no review; or active review for the same `ExtractionId` -> no-op. Publishing the same event again is safe (idempotent).
- **Failure policy:** a subscriber failure surfaces to the publisher. Retry and dead-letter handling is a Phase 2 bus concern and is not specified for Phase 1.
- **Example:**
```json
{
  "tenantId": "11111111-1111-1111-1111-111111111111",
  "documentId": "b1c9a3f4-0d1e-4e7a-8c52-5f1d2f9a7e11",
  "extractionId": "5d0c0f7e-3c6e-4c53-9d0a-2a3f7f3a1b42",
  "documentType": "Invoice",
  "classificationConfidence": 0.91,
  "fields": [{ "fieldId": "7c1e...", "fieldName": "InvoiceNumber", "fieldValue": "INV-1042", "confidence": 0.62, "validationStatus": "NeedsReview" }],
  "validationErrors": [],
  "manualReviewRequired": false,
  "completedAtUtc": "2026-10-22T10:15:00Z"
}
```

### 1.7 Extraction Schema Service Integration

**Owner:** S-002R Extraction Domain. The review module does not own document schemas; it consumes them. Resolves decision D2.

```csharp
public interface IExtractionSchemaService
{
    Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken cancellationToken);
}

public sealed class ExtractionSchema
{
    public string DocumentType { get; init; }
    public IReadOnlyCollection<FieldDefinition> Fields { get; init; }
}

public sealed class FieldDefinition
{
    public string Name { get; init; }
    public bool Required { get; init; }
    public decimal ConfidenceThreshold { get; init; }
}
```

| The schema service owns | The review module owns |
|---|---|
| Required and optional field designation | Review evaluation |
| Per-field confidence requirements | Review queueing |
| Document type definitions | Review processing and decisions |

The review module reaches the service through a required-field resolver adapter. A per-field `ConfidenceThreshold` on the schema takes precedence over the tenant `FieldConfidenceThreshold` for that field. When `GetSchemaAsync` returns `null` (unknown document type), no field is treated as required and reason evaluation uses the tenant threshold only. The field-name to `fieldId` mapping follows the field contract in Section 1.3.

### 1.8 Tenant Review Configuration

Each tenant defines independent review thresholds. Resolves decision D3.

```csharp
public interface ITenantReviewConfigurationProvider
{
    Task<ReviewThresholds> GetAsync(Guid tenantId, CancellationToken cancellationToken);
}

public sealed class ReviewThresholds
{
    public decimal FieldConfidenceThreshold { get; init; }
    public decimal ClassificationThreshold { get; init; }
    public decimal OverallConfidenceThreshold { get; init; }
}
```

**Defaults:** `ClassificationThreshold` 0.80, `OverallConfidenceThreshold` 0.85, `FieldConfidenceThreshold` 0.80.

**Inputs to reason evaluation** (Section 1.4):

| Reason input | Source |
|---|---|
| Classification confidence | `ExtractionCompletedEvent.ClassificationConfidence` against `ClassificationThreshold` |
| Field and overall confidence | `ExtractionCompletedEvent.Fields` against the field threshold (or schema per-field threshold) and `OverallConfidenceThreshold` |
| Validation errors | `ExtractionCompletedEvent.ValidationErrors` (any entry gives `ValidationError`) |
| Manual review flag | `ExtractionCompletedEvent.ManualReviewRequired` |
| Required fields | Schema service (Section 1.7) |

The review module does not determine thresholds; the provider does. Reason evaluation uses the thresholds returned by the provider at creation time.

### 1.9 Manual Review Signaling

Source: `ExtractionCompletedEvent.ManualReviewRequired`. Resolves decision D4.

- `true`: add reason `ManualReviewRequired`; a review is created (primary only when it is the sole reason, Section 1.4 rule 2).
- `false`: the flag adds nothing. Other reasons may still create a review; with no reason, processing continues without a review.
- The review module never recalculates this value. Only the extraction pipeline determines it.

### 1.10 Schema Evaluation Lifecycle

Required-field evaluation against the schema executes twice. Resolves decision D5.

1. **Review creation:** required-field evaluation for accurate `MissingRequiredField` reason assignment and field `Missing` status (Section 1.5).
2. **Review approval:** a final schema verification protects against schema, tenant threshold, policy and configuration changes after creation. Approval re-resolves required fields from the schema service and applies the Section 1.5 rule; any unresolved required field returns 422.

Rejection is a terminal decision that retains draft data (Section 2.6) and does not require resolved fields, so the required-field gate does not apply to it. No other transition (including the system lock/assignment operations) runs schema verification. This is a clarification, not a change to Section 2.6.

### 1.11 Creation Evaluation Clarifications

These readings of sections 1.4 and 1.5 are fixed for review creation:
1. A required field absent from the event is added as an empty field with status `Missing`.
2. A value is empty only when null or empty; whitespace-only counts as a value.
3. A schema field `ConfidenceThreshold` above zero overrides the tenant `FieldConfidenceThreshold` for that field.
4. "Below threshold" is strictly less than; a value equal to the threshold is not low.
5. Overall confidence is the section 5 overall confidence over fields that have a value. With no valued fields it adds no `LowConfidence`.
6. An optional field that is `NeedsReview` or `Missing` adds no reason by itself.
7. A duplicate event (active review for the same extraction in the tenant) is a no-op.
8. An event field without an id receives a generated id.

### 1.12 Placeholder Dependencies (Phase 1)

Until S-002R and platform services exist, the schema service, tenant configuration provider and reviewer-role lookup are placeholders. Each implements `IPlaceholderReviewDependency`; startup logs a warning per placeholder and `/health/ready` reports `Degraded` while any is registered. The placeholder schema service defines no required fields, so `MissingRequiredField` is not produced until the real service is registered.

---

## 2. Server API Contracts

Base path `/api/v1`. All endpoints require authentication, are tenant-scoped (tenant resolved from the token; cross-tenant access returns 404), and return `application/json` or `application/problem+json`.

### 2.1 GET /api/v1/reviews — Review Queue

**Purpose:** Queue listing for the Needs Review, In Review, Approved and Rejected views.

**Query Parameters:**

| Parameter | Type | Required | Description |
|-----------|------|----------|-------------|
| page | int | No | Default 1, min 1 |
| pageSize | int | No | Default 10, 1–100 |
| status | ReviewStatus[] | No | `NeedsReview`, `InReview`, `Approved`, `Rejected` (repeatable). **When omitted the queue returns only the active reviews (`NeedsReview`, `InReview`)**; finished reviews are returned only when requested explicitly. `GET /reviews/stats` still counts every status |
| reason | ReviewReason[] | No | Filter by primary or additional reason |
| assignedTo | guid | No | Reviewer id; `me` is accepted |
| search | string | No | Document name contains (max 200) |
| updatedFrom / updatedTo | date-time | No | Updated range |
| sortBy | string | No | `issueCount`, `confidence`, `documentName`, `updatedAt`, `priority`. When omitted, the default ordering of section 7.2 applies (decision D-S004R-05-Ordering-001) |
| sortDirection | string | No | `asc` / `desc` (default `desc`); reverses the primary key of the chosen or default ordering |

`sortBy=priority` applies the derived ordering from 1.4. 

**Response DTO `ReviewQueueResponse` (200):**
```json
{
  "items": [
    {
      "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
      "documentName": "Invoice XYZ.pdf",
      "reviewReason": "LowConfidence",
      "issueCount": 3,
      "confidence": 0.82,
      "reviewStatus": "NeedsReview",
      "updatedAt": "2026-10-22T10:30:00Z"
    }
  ],
  "totalCount": 145,
  "page": 1,
  "pageSize": 10,
  "hasMore": true
}
```

Queue item fields are limited to: Document Name, Review Reason, Issue Count, Confidence, Review Status, Updated Time (plus the identifier `reviewId`). Optional, non-core: `assignedTo` / `assignedToName`, `lockedBy` / `lockedByName` (the names of the people, so the queue shows who holds a review). Repository-centric fields (document type folders, storage paths, repository ids, processing lifecycle/stage) and extracted field values are **not** returned in the queue; processing lifecycle belongs to the document/extraction APIs and is not duplicated here. `confidence` is the review `overallConfidence` (1.5 / 5.2).

**Errors:** 400 (invalid paging/filter/sort), 401, 403.

### 2.2 GET /api/v1/reviews/{reviewId}/workspace — Review Workspace

**Purpose:** Return everything the Human Validation Center needs to render one review in a single call.

**Contents:** Review metadata, review reason(s), review status, summary statistics, viewer information, extracted fields (existing extraction structure), issue counts.

**Response DTO `ReviewWorkspaceResponse` (200):**
```json
{
  "review": {
    "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
    "documentId": "b1c9a3f4-0d1e-4e7a-8c52-5f1d2f9a7e11",
    "extractionId": "e2a4b6c8-1111-4a2b-9c3d-0a1b2c3d4e5f",
    "documentName": "Invoice XYZ.pdf",
    "documentType": "Invoice",
    "reviewStatus": "InReview",
    "reviewReason": "LowConfidence",
    "reasons": ["LowConfidence", "MissingRequiredField"],
    "assignedTo": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b",
    "assignedToName": "John Reviewer",
    "createdAt": "2026-10-22T10:30:00Z",
    "updatedAt": "2026-10-22T11:05:00Z",
    "lock": {
      "lockedBy": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b",
      "lockedByName": "John Reviewer",
      "acquiredAt": "2026-10-22T11:00:00Z",
      "expiresAt": "2026-10-22T11:15:00Z",
      "isOwnedByCaller": true
    },
    "notes": "Check vendor against PO",
    "rowVersion": "AAAAAAAAB9E="
  },
  "summary": {
    "totalFields": 12,
    "validatedFields": 8,
    "needsReviewFields": 2,
    "missingFields": 1,
    "modifiedFields": 1,
    "issueCount": 3,
    "overallConfidence": 0.82
  },
  "viewer": {
    "documentUrl": "/api/v1/documents/b1c9a3f4-0d1e-4e7a-8c52-5f1d2f9a7e11/content",
    "contentType": "application/pdf",
    "pageCount": 2,
    "coordinateUnit": "points"
  },
  "classificationConfidence": 91,
  "fields": [
    {
      "fieldId": "a0f1d2c3-0000-4aaa-8bbb-111122223333",
      "fieldName": "InvoiceNumber",
      "fieldValue": "INV-2026-001",
      "confidence": 0.62,
      "source": "SmartExtractor",
      "pageNumber": 1,
      "validationStatus": "NeedsReview",
      "reviewState": "NeedsReview",
      "locationMetadata": { "pageNumber": 1, "x": 120.5, "y": 88.0, "width": 140.0, "height": 18.0 }
    },
    {
      "fieldId": "a0f1d2c3-0000-4aaa-8bbb-444455556666",
      "fieldName": "VendorName",
      "fieldValue": null,
      "confidence": 0.0,
      "source": "SmartExtractor",
      "pageNumber": 1,
      "validationStatus": "Missing",
      "reviewState": "NeedsReview",
      "locationMetadata": null
    }
  ]
}
```

Rules:
- `classificationConfidence` is the document's stored classification confidence on a 0-100 scale (the one conversion point is `ConfidenceScale.ToPercent`); it is `null` only when the document has no stored classification. It is the same value the repository APIs return as `classificationConfidence`.
- `fields[].reviewState` is the derived field review state of Section 1.3.
- `fields` is the **existing extraction field array**; draft values (Section 2.3) overlay extracted values so a resumed review shows the reviewer's in-progress state, with `validationStatus = Modified` and `source = Reviewer` for changed fields.
- `summary` is computed per Section 5.
- `viewer.documentUrl` points to the existing document content API; the workspace does not embed a second document contract. The Syncfusion PDF Viewer loads it and uses `fields[].locationMetadata` for navigation/highlight.
- The call is read-only: it does not lock or start the review (see 2.4, 2.5).
- Response includes `ETag` equal to `rowVersion`.

**Errors:** 401, 403, 404.

### 2.3 POST /api/v1/reviews/{reviewId}/draft — Save Draft

**Purpose:** Persist partial progress without completing the review.

**Request DTO `SaveReviewDraftRequest`:**
```json
{
  "modifiedFields": [
    { "fieldId": "a0f1d2c3-0000-4aaa-8bbb-111122223333", "fieldValue": "INV-2026-0001" },
    {
      "fieldId": "a0f1d2c3-0000-4aaa-8bbb-444455556666",
      "fieldValue": "ACME Corp",
      "locationMetadata": { "pageNumber": 1, "x": 40, "y": 30, "width": 120, "height": 16 }
    }
  ],
  "notes": "Vendor confirmed on page 1 header",
  "rowVersion": "AAAAAAAAB9E=",
  "correlationId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301"
}
```

**Response DTO `SaveReviewDraftResponse` (200):**
```json
{
  "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
  "reviewStatus": "InReview",
  "summary": { "totalFields": 12, "validatedFields": 8, "needsReviewFields": 1, "missingFields": 0, "modifiedFields": 3, "issueCount": 1, "overallConfidence": 0.82 },
  "savedAt": "2026-10-22T11:10:00Z",
  "rowVersion": "AAAAAAAAB9F="
}
```

**Draft behavior**
- Requires the caller to hold the review lock (2.4). 
- A field the reviewer edits or confirms gets confidence `1.0` and source `Reviewer` as soon as the draft is saved, so the returned `summary` (including `overallConfidence` and `lowConfidenceFields`) already equals the approved result (Section 5.2).
- Sending only changed fields is sufficient (**partial progress**); fields not listed keep their last draft/extracted value. Sending the same value as the original reverts the field (no longer `Modified`).
- Draft `fieldValue` changes mark the field `Modified`. Draft does **not** run blocking validation; format errors are re-evaluated and reflected in `summary`, but a draft is always savable.
- `notes` replaces the draft review note (max 2000 chars).
- Drafts are stored in `DraftData` (Section 3) and never alter the original extraction result or `ApprovedData`.
- Repeated saves are idempotent per `correlationId`.
- Each save extends the lock expiry (4.2).
- The response carries `ETag: "<rowVersion>"` (transport form of the body `rowVersion`; decision D-S004R-08-02). Clients send the value in the request body; `If-Match` is not read.

**State transitions**
- `NeedsReview` + lock holder saves draft → implicit start: `NeedsReview → InReview` (assigns caller if unassigned) and emits `ReviewStarted` then `ReviewDraftSaved`.
- `InReview` → `InReview`.
- `Approved` / `Rejected` → 409.

**Audit events:** `ReviewDraftSaved` (one per save) and one `FieldModified` per changed field (before/after, Section 8).

**Errors:** 400, 401, 403 (missing permission or assignment ownership violation), 404, 409 (terminal state, `rowVersion` mismatch), 422 (unknown `fieldId`, malformed `locationMetadata`), 423 (lock not held / held by another, see 4.3).

### 2.4 Review Locking — POST /api/v1/reviews/{reviewId}/lock and /unlock

See Section 4 for strategy. Contracts:

**POST /api/v1/reviews/{reviewId}/lock** — request body optional (`{ "correlationId": "..." }`).

**Response DTO `ReviewLockResponse` (200, lock acquired or renewed by the owner):**
```json
{
  "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
  "lockedBy": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b",
  "lockedByName": "John Reviewer",
  "acquiredAt": "2026-10-22T11:00:00Z",
  "expiresAt": "2026-10-22T11:15:00Z",
  "reviewStatus": "InReview"
}
```
Acquiring the lock on a `NeedsReview` review starts it (`NeedsReview → InReview`, `ReviewStarted`).

**POST /api/v1/reviews/{reviewId}/unlock** — releases the lock; **204 No Content**. Idempotent when no lock exists. Only the owner (or a user with `Review.ForceUnlock`) may release. Unlocking does **not** change `reviewStatus`; the review stays `InReview` with its draft so it can be resumed.

**Errors:** 401, 403 (missing permission, or review assigned to another reviewer and caller lacks `Review.Manage`), 404, 409 (review is terminal), 423 Locked (an unexpired lock held by another user; ProblemDetails includes `lockedBy`, `expiresAt`).

### 2.5 POST /api/v1/reviews/{reviewId}/approve

**Purpose:** Approve the review and finalize the data.

**Request DTO `ApproveReviewRequest`:**
```json
{
  "modifiedFields": [
    { "fieldId": "a0f1d2c3-0000-4aaa-8bbb-111122223333", "fieldValue": "INV-2026-0001" }
  ],
  "notes": "Verified against PO system.",
  "rowVersion": "AAAAAAAAB9F=",
  "correlationId": "3f2504e0-4f89-11d3-9a0c-0305e82c3302"
}
```
`modifiedFields` is optional; when omitted the saved draft is used. Any fields supplied are applied on top of the draft.

**Response DTO `ApproveReviewResponse` (200):**
```json
{
  "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
  "reviewStatus": "Approved",
  "approvedBy": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b",
  "approvedAt": "2026-10-22T14:30:00Z",
  "summary": { "totalFields": 12, "validatedFields": 12, "needsReviewFields": 0, "missingFields": 0, "modifiedFields": 3, "issueCount": 0, "overallConfidence": 0.97 },
  "documentStatus": "Completed",
  "documentId": "b1c9a3f4-0d1e-4e7a-8c52-5f1d2f9a7e11"
}
```
The approved field set is stored as `ApprovedData` and uses the same extraction field structure (`fieldValue`, `source`, `locationMetadata`, ...).

`documentStatus` (optional, additive) is the document lifecycle status after the approval has been applied (`Completed`). The document transition itself is performed by the review event drain; the response only reports it. On approval the approved values, confidence, source and location are also written back to the document's stored extraction (idempotent on replay), so the repository and extraction views show the reviewed data.

**Rules:** requires lock ownership; allowed only from `InReview` (a `NeedsReview` review must be started first via lock/draft); approval eligibility follows Section 1.5 (the 422 problem additionally carries the top-level member `"code": "ReviewIncomplete"` when it is caused by unresolved fields): every required field must be resolved (it has a value and its `validationStatus` is `Validated` or `Modified`; the reviewer supplies a value → `Modified`, or confirms → `Validated`), and no field of any kind may remain `NeedsReview`; otherwise 422. Optional fields that are `Missing` do not block approval. Assignment ownership applies (Section 4.4). Lock is released on success.

**Errors:** 401, 403 (missing permission or assignment ownership violation), 404, 409, 422, 423.

### 2.6 POST /api/v1/reviews/{reviewId}/reject

**Request DTO `RejectReviewRequest`:**
```json
{
  "reason": "VendorMismatch",
  "notes": "Vendor does not match PO.",
  "rowVersion": "AAAAAAAAB9F=",
  "correlationId": "3f2504e0-4f89-11d3-9a0c-0305e82c3303"
}
```
`reason` (required, max 100, free-text code) and `notes` (required, max 2000).

**Response DTO `RejectReviewResponse` (200):**
```json
{
  "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
  "reviewStatus": "Rejected",
  "rejectedBy": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b",
  "rejectedAt": "2026-10-22T14:35:00Z",
  "reason": "VendorMismatch",
  "documentStatus": "Rejected",
  "documentId": "b1c9a3f4-0d1e-4e7a-8c52-5f1d2f9a7e11"
}
```
`documentStatus` (optional, additive) is the document lifecycle status after the rejection has been applied; `documentId` identifies the document. A rejected review ends review processing: the document does not proceed to completion or any downstream step.

**Rules:** requires lock ownership and satisfied assignment ownership (Section 4.4); allowed only from `InReview`; draft data is retained for audit; lock is released. Rejecting is final: it never starts a new extraction. The `requiresReExtraction` flag was retired in December 2026 (work item 0001); a request that still sends it gets 400, and stored reviews and events that hold it still load. `Rejected` is terminal for this review.

**Errors:** 401, 403 (missing permission or assignment ownership violation), 404, 409, 422, 423.

### 2.7 POST /api/v1/reviews/{reviewId}/assign and /reassign

**Assign** — `AssignReviewRequest`:
```json
{ "reviewerId": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b", "notes": "Client request", "rowVersion": "AAAAAAAAB9E=", "correlationId": "..." }
```
Response `AssignReviewResponse`: `{ "reviewId", "assignedTo", "assignedToName", "assignedAt", "reviewStatus" }`.

**Reassign** — `ReassignReviewRequest`:
```json
{ "toReviewerId": "9a8b7c6d-1234-4abc-8def-0123456789ab", "reason": "PreviousReviewerUnavailable", "notes": "On leave", "rowVersion": "AAAAAAAAB9E=", "correlationId": "..." }
```
Response `ReassignReviewResponse`: `{ "reviewId", "previousReviewer", "newReviewer", "reassignedAt", "reviewStatus" }`.

**Rules:**
- Assign: allowed in `NeedsReview` or `InReview` when unassigned. Reassign: allowed in `NeedsReview` or `InReview` when assigned.
- Assignment does not change `reviewStatus` and is not a start of review.
- Assignment ownership: once assigned, only the assignee (or a user with `Review.Manage`) may work the review. The restriction applies to **lock acquisition, save draft, approve and reject**. Any other user receives **403 Forbidden** (Section 4.4), never 423. Users holding `Review.Manage` bypass the restriction. Unassigned reviews are not restricted.
- Reassigning an `InReview` review with an active lock requires `Review.Manage`; the existing lock is force-released (`ReviewUnlocked` with `forced=true`) and the draft is kept for the new assignee.
- Terminal reviews → 409. Target reviewer must belong to the tenant and hold the Reviewer role (422 otherwise).
- Requires permission `Review.Assign`.

**Errors:** 400, 401, 403, 404, 409, 422.

**Phase 1 clarifications (decisions D-S004R-09-01 to -04, clarifications only; no contract change):**
- **D-S004R-09-01 `assignedToName`:** no user directory exists in Phase 1, so `assignedToName` is always `null` (the property is present). It is populated once a directory service is available (backlog item B-S004R-09-NAME).
- **D-S004R-09-02 `notes`:** request `notes` are audit-relevant (spec 8.3 tracks notes) and are stored as `notes` in the `ReviewAssigned` / `ReviewReassigned` audit metadata when supplied.
- **D-S004R-09-03 Same reviewer:** reassigning to the current assignee returns 409 (no-op change). Assigning to oneself (caller = target) is allowed.
- **D-S004R-09-04 `reason`:** reassign `reason` is a required free-text code, 1-100 characters, consistent with reject `reason`. There is no closed value set.
- Approval-time schema verification (section 1.10, stage 2) also treats a required field that the schema now demands but the review does not hold as unresolved (`Missing`, 422 `MissingRequiredField`).

### 2.8 GET /api/v1/reviews/{reviewId}/audit

Returns the audit trail (Section 8). Paged (`page`, `pageSize`), filter `eventType`, `fieldId`, order by `occurredAt` ascending. Response `ReviewAuditResponse` with `items[]` of `ReviewAuditEntry` and paging fields. Requires `Review.Audit.Read`.

### 2.9 GET /api/v1/reviews/stats — Queue Statistics

Response `ReviewStatsResponse`:
```json
{
  "byStatus": { "NeedsReview": 200, "InReview": 30, "Approved": 1500, "Rejected": 40 },
  "byReason": { "LowConfidence": 120, "MissingRequiredField": 50, "ValidationError": 40, "ClassificationUncertain": 15, "ManualReviewRequired": 5 },
  "averageReviewDurationSeconds": 750,
  "oldestNeedsReviewAt": "2026-10-22T07:15:00Z"
}
```
Serves queue tab badges and analytics.

### 2.10 Removed / Relocated Endpoints

| v1.0 Endpoint | Disposition |
|---------------|-------------|
| `GET /api/v1/reviews/{id}` | Replaced by `GET /reviews/{reviewId}/workspace` (single detail contract; avoids duplicate extraction structures) |
| `GET /api/v1/reviews/workspace/{workspaceId}/active` | Removed; multi-reviewer workspace is a future enhancement |
| `POST /api/v1/reviews/{id}/escalate` | Removed from V1; covered by `ManualReviewRequired` reason and reassignment; escalation tiers → Future Enhancements |
| `GET /api/v1/review-queue`, `POST /review-queue/{id}/prioritize`, `GET /review-queue/stats` | Consolidated into `GET /reviews` and `GET /reviews/stats`; manual prioritization → Future Enhancements |

### 2.11 Error Handling, ProblemDetails and Validation (OpenAPI-Ready)

All errors use RFC 9457 / RFC 7807 `application/problem+json`. Common shape `ProblemDetails`:

| Property | Type | Description |
|----------|------|-------------|
| type | uri | Stable problem type |
| title | string | Short summary |
| status | int | HTTP status |
| detail | string | Occurrence-specific explanation (no internal details) |
| instance | uri | Request path |
| correlationId | string | Request correlation id |
| errors | ValidationError[] | 400/422 only: `{ "field", "message", "code" }` |
| extensions | object | Problem-specific, e.g. `lockedBy`, `expiresAt`, `currentStatus` |

| Status | type (suffix of `https://api.example.com/problems/`) | Used for |
|--------|------|----------|
| 400 | `validation-error` | Malformed request, bad query parameters |
| 401 | `unauthorized` | Missing/invalid token |
| 403 | `forbidden` | Missing permission; assignment ownership violation on lock, draft, approve or reject (review assigned to another reviewer and caller lacks `Review.Manage`) |
| 404 | `not-found` | Review absent or in another tenant |
| 409 | `state-conflict` | Invalid workflow transition (e.g. approving a `Rejected` review; `currentStatus` extension) and optimistic concurrency failure caused by a `rowVersion` mismatch (Section 4.1.1) |
| 422 | `unprocessable-entity` | Business validation (unknown fieldId, incomplete required fields on approve) |
| 423 | `review-locked` | Existing unexpired lock held by another user / write without lock ownership (never used for assignment ownership violations) |
| 500 | `internal-error` | Unexpected error |

Example 423:
```json
{
  "type": "https://api.example.com/problems/review-locked",
  "title": "Review Locked",
  "status": 423,
  "detail": "This review is being edited by another user.",
  "instance": "/api/v1/reviews/7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10/draft",
  "correlationId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
  "lockedBy": "9a8b7c6d-1234-4abc-8def-0123456789ab",
  "expiresAt": "2026-10-22T11:15:00Z"
}
```

Example 422:
```json
{
  "type": "https://api.example.com/problems/unprocessable-entity",
  "title": "Unprocessable Entity",
  "status": 422,
  "detail": "Review cannot be approved while required fields are unresolved.",
  "errors": [
    { "field": "fields[VendorName]", "message": "Required field has no value.", "code": "MissingRequiredField" }
  ]
}
```

**OpenAPI 3.1 readiness conventions**
- Every endpoint above maps to one operation with `operationId` = command/query name (e.g. `getReviewWorkspace`, `saveReviewDraft`). Tag: `Reviews`.
- Request/response DTOs listed in this section map one-to-one to `components/schemas`; `LocationMetadata`, `ExtractionField`, `ReviewSummary`, `ProblemDetails` and `ValidationError` are shared `$ref` components defined once.
- Enums (`ReviewStatus`, `FieldValidationStatus`, `ReviewReason`) are string enums, serialized by name (PascalCase as in this spec); nullable values use `type: ["string","null"]` (3.1 style).
- Ids are `format: uuid`; timestamps `format: date-time` (UTC, ISO 8601); `rowVersion` is an opaque base64 string.
- Error responses reference `ProblemDetails` with media type `application/problem+json`.
- Security scheme: OAuth2/JWT bearer; permissions listed in Section 10.
- Validation requirements (to be expressed as schema constraints): `pageSize` 1–100; `page` ≥ 1; `notes` ≤ 2000; `search` ≤ 200; `reason` (reject) 1–100; `confidence` 0–1; `locationMetadata.width/height` > 0, `x/y` ≥ 0, `pageNumber` ≥ 1; `modifiedFields` ≤ 500 items with unique `fieldId`; `fieldValue` ≤ 4000 chars; all POST bodies reject unknown properties.
- Mutating POSTs accept an optional `Idempotency`-style `correlationId` (guid) in the body.

---

## 3. Domain Model

### 3.1 Review Aggregate Root

The Review aggregate owns workflow state, lock, draft and approved data. Extraction field structures are reused (Section 1.1) rather than redefined.

```csharp
public class Review : AggregateRoot
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid ExtractionId { get; private set; }

    public string DocumentName { get; private set; }
    public string DocumentType { get; private set; }

    // Workflow
    public ReviewStatus ReviewStatus { get; private set; }      // NeedsReview | InReview | Approved | Rejected
    public ReviewReason ReviewReason { get; private set; }      // primary reason
    public IReadOnlyList<ReviewReason> Reasons { get; }         // all applicable reasons

    // Derived summary (Section 5)
    public int IssueCount { get; private set; }
    public decimal OverallConfidence { get; private set; }

    // Data (existing extraction field structure)
    public IReadOnlyList<ExtractionField> OriginalFields { get; }  // immutable snapshot of extraction result
    public ReviewDraftData DraftData { get; private set; }         // modified fields + notes; null until first draft
    public ReviewApprovedData ApprovedData { get; private set; }   // final fields; set only on Approve

    // Assignment & lock
    public Guid? AssignedTo { get; private set; }
    public DateTime? AssignedAt { get; private set; }
    public ReviewLock Lock { get; private set; }                   // null when unlocked

    // Timeline
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public string RejectionReason { get; private set; }
    public string Notes { get; private set; }

    public byte[] RowVersion { get; private set; }

    // Behaviour (each raises a domain event and an audit entry)
    public void Start(Guid reviewerId);                                   // NeedsReview -> InReview
    public void AcquireLock(Guid reviewerId, TimeSpan duration);          // starts review if NeedsReview
    public void ReleaseLock(Guid userId, bool force);
    public void SaveDraft(Guid reviewerId, IEnumerable<FieldChange> changes, string notes);
    public void Approve(Guid reviewerId, IEnumerable<FieldChange> changes, string notes);
    public void Reject(Guid reviewerId, string reason, string notes);
    public void Assign(Guid reviewerId);
    public void Reassign(Guid toReviewerId, string reason);
}
```

`DraftData` / `ApprovedData` contain lists of `ExtractionField` (same properties as 1.1) plus `notes`; `FieldChange` = `{ FieldId, FieldValue, LocationMetadata? }`. Invariants: terminal states are immutable; `ApprovedData` non-null iff `Approved`; draft/approve/reject require the caller to own an unexpired lock; `OverallConfidence` in [0,1].

The v1.0 `ExtractedData`/`FieldValue` value objects and `ReviewWorkspace` aggregate are **removed** (duplicate of extraction contract / collaboration concept).

### 3.2 Domain Events

`ReviewCreated`, `ReviewAssigned`, `ReviewReassigned`, `ReviewStarted`, `ReviewLocked`, `ReviewUnlocked`, `ReviewDraftSaved`, `FieldModified`, `ReviewApproved`, `ReviewRejected`. External consumers (downstream processing, notifications) subscribe to `ReviewApproved` and `ReviewRejected`; the others feed audit and analytics.

---

## 4. Review Locking Strategy

Enterprise review must prevent concurrent modification of the same review.

### 4.1 Model
- **Pessimistic lock** per review, one owner at a time (`ReviewLock`: `ReviewId`, `LockedBy`, `AcquiredAt`, `ExpiresAt`).
- **Default duration:** 15 minutes (tenant-configurable 5–60); lock is renewed by the owner calling `/lock` again or by any successful `/draft` save.
- **Optimistic concurrency** (`rowVersion`) additionally protects against stale writes, e.g. an expired lock re-acquired by another user.

### 4.1.1 Concurrency Control

- **`rowVersion` is the canonical persistence concurrency mechanism** for the Review aggregate (Section 3.1). It changes on every successful mutation.
- **`ETag` is the transport representation of `rowVersion`** (same opaque value). Responses expose it: the workspace response carries `ETag` and `review.rowVersion` (Section 2.2).
- **Mutating operations submit `rowVersion`** in the request body: Save Draft, Approve, Reject, Assign, Reassign. The server compares it with the stored value before applying the change.
- A mismatch returns **409 Conflict** with problem type `state-conflict` (Section 2.11). The client reloads the workspace and retries with the new `rowVersion`.
- **V1 does not require `If-Match` headers.** Clients use the `rowVersion` returned by workspace responses. Future versions may add `If-Match` support (mapped to the same `rowVersion` check) without changing domain behavior.
- Lock acquisition/release (Section 2.4) is governed by the lock rules in 4.3, not by `rowVersion`.

### 4.2 Expiration
An expired lock is treated as absent. Any user may then acquire it; the previous owner's next write fails with 423 and the client should reload the workspace (the draft saved before expiry is preserved). A background sweep may purge expired rows; correctness must not depend on it (expiry is evaluated at read time).

### 4.3 Conflict Handling
| Situation | Result |
|-----------|--------|
| Lock requested, held by another and unexpired | 423 `review-locked` with `lockedBy`, `expiresAt` |
| Lock requested by a user who is not the assignee, review assigned to another reviewer, caller lacks `Review.Manage` | 403 `forbidden` (assignment ownership; the review is not locked) |
| Lock requested by current owner | 200, expiry renewed |
| Draft/approve/reject without owning an unexpired lock | 423 |
| `rowVersion` mismatch | 409 `state-conflict` |
| Lock on `Approved`/`Rejected` review | 409 |

Acquisition is atomic (single conditional insert/update on `ReviewLock`) so two simultaneous requests cannot both succeed.

### 4.4 Multi-User Protection
- Other users may open the workspace read-only; `lock.isOwnedByCaller=false` signals the client to disable editing and show the owner.
- A user other than the assignee may lock, save a draft, approve or reject only when the review is unassigned or the caller holds `Review.Manage` (which bypasses assignment ownership). The check is evaluated before the lock check. Otherwise the request is denied with **403 Forbidden** because of assignment ownership, not 423: the resource is not locked, the caller simply lacks edit rights on the assigned review. **423 Locked is reserved for an existing, unexpired lock held by another user** (and for write operations without lock ownership).
- Managers may force-unlock (`Review.ForceUnlock`); event is audited with the acting user and `forced=true`.
- Queue items expose `lockedBy` so the UI can show who is working on a review.

### 4.4.1 Phase 1 Implementation Notes (decisions D-S004R-07-01, D-S004R-07-02)
- Phase 1 `rowVersion` is an in-memory counter that changes on every raised domain event; Phase 2 replaces it with the database concurrency token (same opaque value, same `ETag`).
- The lock is held on the Review aggregate; `IReviewLockRepository` is retained for Phase 2 and is not used until then.
- The lock duration is clamped to 5–60 minutes (default 15); out-of-range configuration is silently clamped.
- Domain events are drained at save: extract, write audit, clear; Phase 2 uses a transactional outbox. Events are never processed twice. Implemented in WP-S004R-08; made replayable after an audit failure in WP-S004R-08R (D-S004R-08-03).
- `ReviewApproved`/`ReviewRejected` are published to a bounded in-process channel (capacity 1024, back-pressure by waiting, no drops) and consumed by a hosted service; a reject never queues an extraction (the re-extraction flag was retired in December 2026, work item 0001, replacing D-S004R-08-03). Phase 2 replaces the channel with the outbox.
- `Review.Manage` bypasses assignment ownership only; the lock, state and rowVersion checks still apply (D-S004R-08-01).
- Acceptance (WP-S004R-08): `rowVersion` changes on every mutation (draft save/update, approve, reject, lock renew/release).

#### 4.4.2 Event reliability and operational readiness (decision D-S004R-08-04)
- Publication failure after the audit write never loses the event: it is recorded with failure evidence (event, correlation id, error, timestamp, attempts) and is eligible for republish.
- The review event consumer retries transient failures up to 3 attempts (1 s, 2 s backoff); permanent failures and exhausted retries go to a dead-letter store that can be queried by review.
- `POST /reviews/{id}/draft` returns `ETag` equal to `rowVersion` (covered by API tests).
- Phase 2: transactional outbox, background publisher with retry, PostgreSQL dead-letter table (see the decision record for the table design and migration requirements).
- Operational notes: monitor failed-event and dead-letter counts; Phase 1 stores are in memory and are lost on restart.

#### 4.4.3 Retry worker, failure recording and tenant-scoped support queries (decision D-S004R-08-05)
- A hosted worker sweeps failed publications (default every 30 s, `MaxRetryCount` 5, `Enabled` switch) and republishes them; exhausted or permanent failures are dead-lettered. No manual intervention is needed.
- If a publish fails and the failure cannot be recorded, the request fails with a 500 and a Critical log carries the evidence (event type, review, tenant, correlation, both errors). The audit entry remains for reconciliation.
- Failed-event and dead-letter queries always take a tenant; there is no cross-tenant query. Shutdown interrupts retry waits promptly and dead-letters the in-flight event (`ShutdownInterrupted`).
- Phase 2: the transactional outbox publisher and the `ReviewEventDeadLetter` table replace the in-memory worker and stores (WP-S004R-02R, WP-S004R-10).

### 4.5 Review Resume Behavior
Locking a review that is `InReview` with a saved `DraftData` returns the same review; the next workspace call overlays the draft onto fields. The previous owner returning after expiry re-acquires the lock (if free) and resumes from the draft. Unlock never discards draft data; `NeedsReview` is not re-entered once started.

---

## 5. Review Workspace Summary Model

| Metric | Definition |
|--------|-----------|
| totalFields | Count of fields in the extraction result |
| validatedFields | Fields with `validationStatus = Validated` |
| needsReviewFields | Fields with `validationStatus = NeedsReview` |
| missingFields | Fields with `validationStatus = Missing` |
| modifiedFields | Fields with `validationStatus = Modified` |
| issueCount | `needsReviewFields + missingFields` |
| overallConfidence | See 5.2 |

### 5.1 Calculation Rules
- Computed from the **effective** field set (extracted values overlaid with draft values) at read/save time and persisted on the Review (`IssueCount`, `OverallConfidence`) for queue sorting/filtering.
- Each field has exactly one validation status, so `validated + needsReview + missing + modified = totalFields`.
- A `Modified` field is considered resolved and does **not** count toward `issueCount`. Reverting a field to its original value restores its prior status.
- Reviewer confirmation of a `NeedsReview` field (value unchanged) sets it `Validated`.
- `issueCount` is always `needsReviewFields + missingFields`, including optional `Missing` fields. For an `Approved` review it is 0 when every field was resolved, and may be greater than 0 only because of optional fields left `Missing`/`NeedsReview`; `issueCount` never affects approval eligibility.

### 5.2 Overall Confidence
**One model for every screen.** Overall confidence is computed by the shared `ConfidenceCalculator` / `ReviewSummaryCalculator` and is used by the Repository/Documents APIs, the review queue, the workspace summary and the extraction summary, so the same document shows the same number everywhere.

- Mean of `confidence` over **business** fields that have a value, excluding `Missing` fields, rounded to 2 decimals; `0` when no field has a value.
- System and placeholder fields (`FileName`, `Document Type`, `File Size`, `RawResult`, `RawJson`, `Metadata`, `PageCount`) are never counted.
- Input scores may be on a 0-1 or a 0-100 scale; both are normalized to 0-1 (values above 1 are divided by 100) before averaging. There is no hard-coded fallback confidence.
- A field the reviewer edits or confirms is counted with confidence `1.0` (source `Reviewer`) as soon as the draft is saved, not only at approval, so the draft summary equals the approved summary.
- Confidence is informational and never alters ReviewStatus.

---

## 6. Review States

### 6.1 State Machine

```
 (extraction completes, reason applies)
                 │
                 ▼
          ┌─────────────┐
          │ NeedsReview │
          └──────┬──────┘
                 │ Start (lock acquired / first draft)
                 ▼
          ┌─────────────┐  ◄── SaveDraft / lock / unlock (stays InReview)
          │  InReview   │
          └──────┬──────┘
          Approve│        │Reject
                 ▼        ▼
           ┌──────────┐ ┌──────────┐
           │ Approved │ │ Rejected │
           └──────────┘ └──────────┘
```

The paths are exactly `NeedsReview → InReview → Approved` and `NeedsReview → InReview → Rejected`. v1.0 `Pending` is renamed **NeedsReview**; `InProgress` is renamed **InReview**; `Escalated` and the `Created`/`Completed` pseudo-states are removed.

### 6.2 State Definitions

| State | Description | Transitions out | Roles |
|-------|-------------|-----------------|-------|
| **NeedsReview** | Awaiting a reviewer; may be assigned | → InReview | Reviewer, Manager |
| **InReview** | Reviewer working; draft may exist; lock may be held or expired | → Approved, Rejected | Reviewer, Manager |
| **Approved** | Data approved and finalized | Terminal | — |
| **Rejected** | Extraction rejected; optional re-extraction creates a *new* review | Terminal | — |

### 6.3 Transition Rules
| From | To | Trigger | Conditions |
|------|----|---------|-----------|
| NeedsReview | InReview | Lock or first draft | Caller authorized; lock acquired |
| InReview | InReview | Draft, lock, unlock, assign, reassign | — |
| InReview | Approved | Approve | Lock owned; assignment ownership satisfied; every required field resolved (`Validated`/`Modified`) |
| InReview | Rejected | Reject | Lock owned; reason and notes supplied |

Every other transition (including approve/reject directly from `NeedsReview`, and any change from a terminal state) returns **409**. Assignment never changes state.

---

## 7. Review Queue Design

### 7.1 Queue Views
The four client queues are filtered views over the same `GET /reviews` endpoint: **Needs Review** (`status=NeedsReview`), **In Review** (`status=InReview`), **Approved** (`status=Approved`), **Rejected** (`status=Rejected`). "My reviews" uses `assignedTo=me`.

### 7.2 Ordering and Assignment
- Default ordering (no `sortBy`), identical for every view (decision D-S004R-05-Ordering-001): (1) `createdAt` descending, (2) derived priority (1.4: reason weight, then higher `issueCount`), (3) `reviewId` ascending. An explicit `sortBy` replaces keys 1 and 2; `reviewId` ascending always breaks remaining ties. Clients wanting the priority-first order for Needs Review / In Review send `sortBy=priority`.
- Auto-assignment, skills routing, SLA tiers and manual priority are not V1 requirements; assignment is manual via `/assign` or implicit on start when unassigned. Pool routing per reason (1.4) is expressed through permissions/filters.
- Queue responses contain only the fields listed in 2.1 and no extracted values or repository/processing-lifecycle data.

### 7.3 Monitoring
Counts by status and reason and the oldest `NeedsReview` item come from `/reviews/stats`. Alerts on queue age are an operations concern built on those metrics.

### 7.4 Queue and Statistics Rules (assumptions fixed in WP-S004R-05R)
1. **Reason counting:** a review counts under every reason in `reasons[]` (primary and additional). `byReason` values can therefore sum to more than the number of reviews; the `reason` queue filter uses the same rule, so `byReason[x]` equals the queue total for `reason=x`.
2. **Average duration:** `averageReviewDurationSeconds` is the mean of `completedAt - startedAt` over Approved and Rejected reviews that have both timestamps, rounded to whole seconds (half away from zero). It is `null` when there are none.
3. **Oldest NeedsReview:** the minimum `createdAt` among NeedsReview reviews, `null` when none.
4. **Missing tenant:** an authenticated token without a valid, non-empty tenant id is 403. An unauthenticated request is 401.
5. **Range filter:** `updatedFrom` and `updatedTo` are both inclusive; `updatedFrom` after `updatedTo` is 400. Values without an offset are read as UTC.
6. **Binding errors:** non-numeric or out-of-range `page` / `pageSize` (for example `abc`, `-1`, `0`, `101`) and unknown enum, sort or direction values are 400 `validation-error` problem+json with an `errors[]` entry per field.
7. **Expired locks:** a lock whose `expiresAt` has passed is not reported as `lockedBy`.
8. **Phase 2 queries:** the queue and statistics are computed in memory in Phase 1. Query contracts and index requirements for the database are in the WP-S004R-02R backlog.

---

## 8. Audit Specification

### 8.1 Audit Entry
Every state-changing action writes one immutable `ReviewAuditEntry` in the same transaction as the change.

```json
{
  "auditId": "d4c3b2a1-0000-4e5f-8a9b-1c2d3e4f5a6b",
  "reviewId": "7f1c0c8e-3a0b-4a53-9d0e-2f3f6b6d1a10",
  "tenantId": "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d",
  "eventType": "FieldModified",
  "occurredAt": "2026-10-22T11:10:00Z",
  "actor": { "id": "5d9e0a2b-7c44-4e0f-b1a2-3c4d5e6f7a8b", "name": "John Reviewer", "role": "Reviewer" },
  "fieldChanges": [
    {
      "fieldId": "a0f1d2c3-0000-4aaa-8bbb-111122223333",
      "fieldName": "InvoiceNumber",
      "before": { "fieldValue": "INV-2026-001", "validationStatus": "NeedsReview", "locationMetadata": { "pageNumber": 1, "x": 120.5, "y": 88.0, "width": 140.0, "height": 18.0 } },
      "after":  { "fieldValue": "INV-2026-0001", "validationStatus": "Modified",    "locationMetadata": { "pageNumber": 1, "x": 120.5, "y": 88.0, "width": 140.0, "height": 18.0 } }
    }
  ],
  "changes": { "reviewStatus": { "before": "InReview", "after": "InReview" } },
  "context": { "correlationId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "ipAddress": "192.168.1.100" }
}
```

### 8.2 Required Events

| Event | Actor | Details Logged (before → after) |
|-------|-------|--------------------------------|
| **ReviewCreated** | System | Document, extraction id, reason(s), initial summary; status ∅ → NeedsReview |
| **ReviewAssigned** | Manager/System/Reviewer | assignedTo ∅ → reviewer |
| **ReviewReassigned** | Manager | assignedTo old → new, reason |
| **ReviewStarted** | Reviewer | status NeedsReview → InReview, startedAt |
| **ReviewLocked** | Reviewer | lock owner ∅ → user, expiresAt (renewals logged with `renewed=true`) |
| **ReviewUnlocked** | Reviewer/Manager/System | lock owner user → ∅; `forced` and `expired` flags |
| **ReviewDraftSaved** | Reviewer | Changed field count, notes before/after, summary after |
| **FieldModified** | Reviewer | Per field: value, validationStatus, locationMetadata before/after |
| **FieldValidated** | Reviewer | Per field, reviewer intent: the value was confirmed unchanged (same before/after payload as `FieldModified`) |
| **FieldCorrected** | Reviewer | Per field, reviewer intent: the value was changed (same before/after payload as `FieldModified`) |
| **ReviewCompleted** | Reviewer | Approval only: the review is complete and the document is released as reviewed (`decision=Approved`, `documentId`). Recorded immediately before `ReviewApproved`. Integration extension point (Section 8.3) |
| **ReviewApproved** | Reviewer | status InReview → Approved, final summary, notes |
| **ReviewRejected** | Reviewer | status InReview → Rejected, reason, notes |

### 8.3 Before / After and Field-Level Tracking
- Every entry records `before` and `after` for each changed attribute (status, assignment, lock, notes).
- **Field-level tracking:** one `fieldChanges[]` item per field per save/approve, containing `fieldId`, `fieldName` and before/after `fieldValue`, `validationStatus`, `locationMetadata`. `before` is always relative to the previous *saved* state (draft or original), so replaying entries in order reconstructs any field's history.
- `FieldModified` is emitted per field; if a save changes N fields, one `ReviewDraftSaved` plus N `FieldModified` are written with the same `correlationId`.
- Reverting to the original value is recorded as a change (not deleted).
- **Reviewer intent.** `FieldModified` keeps its meaning and is still emitted exactly as before (value or status changed); it is the event the audit replay consumes. Beside it, one intent event is emitted per affected field: `FieldCorrected` when the value changed, otherwise `FieldValidated` when the reviewer confirmed the unchanged value (including a field that was already valid and is taken over by the reviewer). All three carry the same metadata and the same typed `fieldId`, so `fieldChanges[]` is identical for them.
- **Document history.** `GET /documents/{id}/history` (and `/reviews/{id}/history`) returns the same structured `fieldChanges[]` on each field-level event (empty for every other event: `fieldId`, `fieldName`, `before` and `after` with `fieldValue`, `validationStatus`, `locationMetadata`). `additionalMetadata` is unchanged, so existing consumers keep working.
- **Review completion and the Integration Runtime extension point.** Approval raises the domain event `ReviewCompleted` (carrying `reviewId`, `documentId`, reviewer, time) once, before `ReviewApproved`. It is a pure extension point: Review Workflow registers no subscriber and performs no export, queue, delivery or connector work. The future Integration Runtime (S-009) subscribes to it. A rejection never raises `ReviewCompleted`; its audit trail keeps the legacy `ReviewCompleted` entry with `decision=Rejected` right before `ReviewRejected`, as before.
- **Export audit.** Generating a document-history export or a review-audit export records one `ExportGenerated` entry on the document's audit trail (it appears in the document history) with `documentId`, `exportType` (`DocumentHistory` or `ReviewAudit`), `format`, `generatedBy` and `generatedAt`. The entry is written after the file is built, so it is not part of the file it describes, and the export response is unchanged. Queued/started/succeeded/failed export events belong to the future integration runtime and are out of scope.

### 8.4 Compliance & Retention
Retention 7 years; append-only (no update/delete API); access limited to `Review.Audit.Read`; HMAC integrity signing; encryption at rest; export (CSV, JSON) of the review audit trail. Audit logging must never be disabled or suppressed.

---

## 9. CQRS

Aligned with the platform's CQRS/DDD approach: commands mutate the Review aggregate through a handler and publish domain events; queries read via read models and never modify state.

### 9.1 Queries
| Query | Endpoint | Returns |
|-------|----------|---------|
| GetReviewQueueQuery | `GET /reviews` | `ReviewQueueResponse` |
| GetReviewWorkspaceQuery | `GET /reviews/{reviewId}/workspace` | `ReviewWorkspaceResponse` |
| GetReviewAuditQuery | `GET /reviews/{reviewId}/audit` | `ReviewAuditResponse` |
| GetReviewStatsQuery | `GET /reviews/stats` | `ReviewStatsResponse` |
| GetAssignableReviewersQuery | `GET /reviews/reviewers` (needs `Review.Assign`) | People a review can be assigned to: active users with a review role, each with the number of open reviews |

### 9.2 Commands
| Command | Endpoint | Event(s) |
|---------|----------|----------|
| StartReviewCommand | implicit via lock or first draft | ReviewStarted |
| SaveReviewDraftCommand | `POST /reviews/{id}/draft` | ReviewDraftSaved, FieldModified |
| ApproveReviewCommand | `POST /reviews/{id}/approve` | ReviewApproved (+ FieldModified) |
| RejectReviewCommand | `POST /reviews/{id}/reject` | ReviewRejected |
| AssignReviewCommand | `POST /reviews/{id}/assign` | ReviewAssigned |
| ReassignReviewCommand | `POST /reviews/{id}/reassign` | ReviewReassigned |
| AcquireReviewLockCommand | `POST /reviews/{id}/lock` | ReviewLocked (+ ReviewStarted) |
| ReleaseReviewLockCommand | `POST /reviews/{id}/unlock` | ReviewUnlocked |

`ReviewCreated` is raised by an internal `CreateReviewCommand`, issued by the `ExtractionCompletedEvent` subscriber (Section 1.6) when the event satisfies the creation rules in 1.4. Every handler validates tenant context and permission before loading the aggregate; long-running follow-ups (re-extraction, downstream publishing) are asynchronous via the job queue and do not block the HTTP response.

---

## 10. Authorization

| Permission | Allows |
|------------|--------|
| Review.Read | Queue, workspace (read-only) |
| Review.Work | Lock, unlock (own), draft, approve, reject (on reviews assigned to the caller or unassigned) |
| Review.Assign | Assign, reassign |
| Review.Manage | Bypass assignment ownership for lock, draft, approve and reject on reviews assigned to others (without it: 403); reassign locked reviews |
| Review.ForceUnlock | Release another user's lock |
| Review.Audit.Read | Audit trail and export |

All queries/commands are filtered by tenant; cross-tenant ids return 404.

### 10.1 Review Authorization Model

- **Permission claims:** permissions travel in the `permission` claim, one claim per permission, with the values in the table above. Policy names equal permission names (`Review.Read`, `Review.Work`, `Review.Assign`, `Review.Manage`, `Review.ForceUnlock`, `Review.Audit.Read`). A policy requires an authenticated user holding that claim.
- **Operation mapping:** queue, workspace and stats require `Review.Read`; lock, unlock, draft, approve and reject require `Review.Work`; assign and reassign require `Review.Assign`; audit requires `Review.Audit.Read`. The mapping is the operationId table `ReviewEndpointPermissions`.
- **Granularity:** the permission set is exactly the six above. Separate queue/view/approve/reject permissions do not exist; approve and reject are covered by `Review.Work`.
- **Reviewer access rules:** assignment ownership, force unlock and locked reassign are enforced by handlers (sections 2 and 4), using `Review.Manage` and `Review.ForceUnlock`.
- **Tenant isolation:** the tenant comes from the token; a review is always loaded through the tenant-scoped repository, so another tenant's review is 404. An assignment target must be a Reviewer of the tenant (422 otherwise), checked through `IReviewerRoleLookup`.
- **Failure responses:** 401, 403, 404, 409, 422 and 423 on review routes are `application/problem+json` (section 2.11) for both handler errors and authorization failures.
- **Phase 1 identity:** the placeholder authentication handler grants every review permission; the test header `X-User-Permissions` narrows it. The placeholder `IReviewerRoleLookup` accepts every user as a Reviewer. Both are replaced when platform authentication and user/role management exist.

### 10.2 Identity Resolution Rules

- **User identifier:** the authenticated user is identified by an immutable **guid**, carried in the `sub` claim (or `nameidentifier`). Display names are never identifiers.
- **Tenant identifier:** a guid in the `tenant_id` claim (`tid` accepted). Missing or invalid is 403.
- **Single resolver:** every review controller obtains tenant, user id and permissions through `IReviewPrincipalResolver`; no controller reads claims directly.
- **Operations that act as a user** (`assignedTo=me`, lock, draft, approve, reject, assign) require a guid user id. A token whose subject is not a guid is rejected with 401 on those operations; read-only operations that do not need the user id still succeed.
- **Reviewer identity:** `assignedTo`, `reviewerId`, `toReviewerId`, `lockedBy` and `completedBy` hold this same guid. The reviewer-role lookup is called with this guid.
- **Phase 1 placeholder identity:** the placeholder handler issues the default user `22222222-2222-2222-2222-222222222222` and default tenant `11111111-1111-1111-1111-111111111111`; `X-User-Id` / `X-Tenant-Id` override them for testing and must be guids to act as a user.

---

## 11. Persistence Design

Persistence is phased, following the S-003A pattern. The repository contracts (`IReviewRepository`, `IReviewLockRepository`, `IReviewAuditRepository`) are the contractual boundary; Domain and Application depend only on them.

```text
Phase 1 (WP-S004R-02):  Domain <- Application <- Repository Contracts <- InMemory Repositories (ConcurrentDictionary)
Phase 2 (WP-S004R-02R): Domain <- Application <- Repository Contracts <- EF Core Repositories <- PostgreSQL
```

Phase 1 is fully functional without a database. Locks are logical and process-local (lost on restart, not shared across instances); this limitation is explicit. Phase 2 (EF Core, PostgreSQL/Npgsql, entity configurations, concurrency tokens, lock table with unique constraint, audit tables, queue indexes, reversible migrations, Testcontainers tests) replaces storage only, with no Domain or Application change. The responsibilities below apply to both phases; physical schema is defined in Phase 2.

| Entity / Table | Responsibility |
|----------------|----------------|
| **Review** | One row per review: tenant, document and extraction references, ReviewStatus, primary ReviewReason, IssueCount, OverallConfidence, assignment, timeline, completion data, notes, RowVersion. Indexed for queue queries (tenant, status, reason, assignee, updatedAt, issueCount). Holds no document binary or repository data. |
| **ReviewField** | One row per extraction field per review: `fieldId` (from extraction), original snapshot, current draft value, validationStatus, locationMetadata (PageNumber, X, Y, Width, Height), source, confidence; approved value after approval. Mirrors the extraction field contract; no second field model. Supports `DraftData`/`ApprovedData`. |
| **ReviewAudit** | Append-only audit entries (event type, actor, before/after, field-level changes, context, HMAC). No updates or deletes; partition/retention per 7-year policy. |
| **ReviewLock** | At most one row per review: owner, acquired, expires. Unique constraint on review enforces atomic acquisition. Expired rows are ignored at read time and may be purged. |
| **ReviewReason** (child of Review) | The set of applicable reasons per review, to support filtering and analytics by any reason. |

---

## 12. Implementation Phases

| Phase | Scope | Success Criteria |
|-------|-------|------------------|
| 1 Foundation | Review aggregate, state machine (NeedsReview/InReview/Approved/Rejected), persistence (Review, ReviewField, ReviewReason), review creation rules, `GET /reviews`, `GET /reviews/{id}/workspace` | Domain unit tests; queue and workspace reuse extraction contract; tenant isolation tests |
| 2 Review Operations | Locking, Save Draft, Approve, Reject, summary calculations | Lock concurrency tests; draft resume; transitions rejected where invalid (409/423) |
| 3 Assignment & Audit | Assign/reassign, ReviewAudit with field-level before/after, audit query and export, stats endpoint | All 10 audit events emitted; audit immutable; 7-year retention configured |
| 4 Hardening | Indexing, load tests, security review, OpenAPI 3.1 document generation | P95 < 500 ms; no critical/high findings; OpenAPI validates without manual redesign |

---

## 13. Dependencies, NFRs, Metrics

**Internal:** Extraction (S-002R) for field contract and extraction-completed events; Document service for content/preview; User/Role management; AuthN/AuthZ; Notification (assignment alerts); Audit.  
**External:** Syncfusion PDF Viewer (client) consuming `locationMetadata`; SQL Server/PostgreSQL; message bus for events.

| Requirement | Target |
|-------------|--------|
| Availability | 99.9% |
| Response time | P95 < 500 ms, P99 < 1000 ms (workspace ≤ 1 s for 500 fields) |
| Concurrent users | 1000+ |
| Audit coverage | 100% of state-changing actions |
| Data retention | 7 years |
| RTO / RPO | < 4 h / < 15 min |

Metrics: review throughput, time in `NeedsReview`, time to approval, approval vs. rejection ratio, field modification rate, reason mix, error rate < 0.1%, test coverage > 80%.

---

## 14. Future Enhancements

Out of scope for V1; the Review remains a Human Validation Center, not a collaboration platform. Moved from v1.0 (removed `ReviewWorkspace` aggregate, `WorkspaceParticipant`, workspace APIs, SignalR sync):

- Multi-reviewer collaboration
- Workspace participants and workspace roles (secondary reviewer, supervisor, observer)
- Comments
- Mentions (@mentions)
- Workspace chat / team communication
- Shared review sessions
- Real-time collaborative editing and real-time workspace synchronization
- Escalation workflow (`Escalated` state, target roles)
- Manual priority overrides, SLA tiers, auto-assignment/skills routing, bottleneck analytics
- Compliance report generation beyond audit export

Note: single-reviewer review notes (`notes` on draft/approve/reject) remain in V1; they are not comments.

---

## 15. Validation Against S-004R Objectives

| Objective | Covered by |
|-----------|-----------|
| ✅ Human Validation Center | Workspace API (2.2), Section 14 scope boundary |
| ✅ Needs Review Queue | 2.1, 7.1 (`status=NeedsReview`) |
| ✅ In Review Queue | 2.1, 7.1 (`status=InReview`) |
| ✅ Approved Queue | 2.1, 7.1 |
| ✅ Rejected Queue | 2.1, 7.1 |
| ✅ Review Reasons | 1.4, queue field `reviewReason`, filter `reason` |
| ✅ Validation Issues | Field `validationStatus` (1.3), `issueCount` (5) |
| ✅ Confidence Verification | Field `confidence`, `overallConfidence` (5.2) |
| ✅ Highlight Navigation | `locationMetadata` (1.2), `viewer` block (2.2) |
| ✅ Save Draft | 2.3 |
| ✅ Approve | 2.5 |
| ✅ Reject | 2.6 |
| ✅ Assignment | 2.7 |
| ✅ Audit Trail | Section 8, 2.8 |
| ✅ Responsive Client Integration | Single-call workspace, compact queue DTO, paging, ETag/rowVersion, ProblemDetails; no layout concerns on the server |
| ✅ No Repository Duplication | Queue and workspace carry no repository/processing-lifecycle fields; document content via existing document API; extraction field model reused |

---

## 16. Glossary

| Term | Definition |
|------|-----------|
| **Review** | Human validation of one extraction result |
| **ReviewStatus** | Workflow state: NeedsReview, InReview, Approved, Rejected |
| **ValidationStatus** | Per-field state: Validated, NeedsReview, Missing, Modified |
| **Review Reason** | Why a review was created (1.4) |
| **locationMetadata** | Canonical field bounding region used for PDF navigation/highlight |
| **Draft** | Saved partial review progress, not yet approved |
| **Review Lock** | Time-limited exclusive edit right on a review |
| **Confidence** | Extraction confidence for a field (0–1); overall confidence follows Section 5.2 |

## 17. Related Specifications

- **S-002R:** Document Classification and Extraction (source of the extraction field contract)
- **S-003R:** Document Repository and Inbox
- **S-005R / S-006R:** Validation and QA, Reporting (Future)

---

**Status:** ✅ APPROVED FOR IMPLEMENTATION  
**Last Updated:** October 22, 2026  
**Version:** 2.0
