# Decision Record: WP-S004R-04 blocked at T-04.0

Status: RESOLVED. D1-D5 are accepted and recorded in spec sections 1.6-1.10. (Original text below kept for history.) Implementation stopped before any WP-04 code was written.

## Why
T-04.0 requires written confirmation of three contracts before T-04.1 to T-04.4 can start (Backlog line 373: "T-04.0 blocks WP-04"; risk R2; open item 548-549). A repository search found none of them:

1. **Extraction-completed event.** No event type, publisher or subscription mechanism exists. There is only `ProcessingStage.ExtractionCompleted` (an enum value) and the stage update in `BackgroundDocumentProcessor`. There is no event bus. The payload (tenantId, documentId, extractionId, fields, classification confidence) is undefined.
2. **Extraction schema service.** No interface exists that returns required/optional field designation (§1.5 says the schema service owns it). Writing `IRequiredFieldResolver` over a guessed interface would invent a contract.
3. **Tenant confidence thresholds.** There is no config source or setting for field, overall or classification thresholds (§1.4). Without it the LowConfidence, ClassificationUncertain and ValidationError triggers can't be evaluated. Classification confidence and validation-rule results also have no defined input.

Also open (Backlog 549): whether the schema service is queried at creation only, or also at approval.

## Decisions needed from the owner
- D1. Event contract: name, payload and delivery (in-process via the job queue, or a bus).
- D2. Schema service interface: a method such as `GetRequiredFieldsAsync(tenantId, extractionId)` and its owning module.
- D3. Threshold source: per-tenant setting store and defaults; where classification confidence and validation errors come from.
- D4. How `ManualReviewRequired` is signalled (document-type policy or a flag on the event).
- D5. Confirm the schema is queried at creation and at approval.

## Not blocked, ready once D1 to D5 are answered
The domain already has `Review.Create` (precedence and snapshot) and raises `ReviewCreated`. Remaining work: reason evaluator, resolver adapter, `CreateReviewCommand` handler, duplicate guard, subscriber, and tests.

## Not done on purpose
No code was added for WP-04. Mocking the three contracts would be an invented contract and could drift from S-002R.

## Stabilization addendum
Assumptions from the WP-04 gate review are now spec 1.11 (eight clarifications); the publication contract is spec 1.6.1; placeholder reporting is spec 1.12. No decision remains open.
