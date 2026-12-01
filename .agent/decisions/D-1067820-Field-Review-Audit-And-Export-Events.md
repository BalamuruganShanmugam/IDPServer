# D-1067820-B — Field review intent events, structured history field changes, export audit

Status: IMPLEMENTED in PR for task 1067820. Spec: S-004R §8.2, §8.3.

## Decisions
| Topic | Decision |
|---|---|
| Reviewer intent | New domain events `FieldValidated` and `FieldCorrected`, raised beside `FieldModified` by `Review.RaiseFieldEvents` (used by SaveDraft and Approve). `FieldModified` is unchanged and remains the replay input. |
| Validated vs corrected | Value changed -> `FieldCorrected`. Value kept and status moved to Validated, or an already-valid field taken over by the reviewer -> `FieldValidated`. Untouched fields raise nothing. |
| Audit entry | The three field events share one metadata writer and one typed `FieldId`, so replay, `fieldChanges[]` and the signed payload are identical in shape. |
| History DTO | `DocumentHistoryEventDto.FieldChanges` (additive, defaults to empty), built from the review ledger with the same mapping as the review audit. `AdditionalMetadata` is untouched. |
| Catalogue | `FieldValidated` ("Field Validated") and `FieldCorrected` ("Field Corrected"), category Review. Not de-duplicated, like `FieldModified`. |
| Export audit | `ExportGenerated` on the document audit trail for document-history exports (API) and review-audit exports (handler). Review ledger entries are signed and append-only, so they are not used. Recorded after the file is built. |
| Out of scope | ExportQueued, ExportStarted, ExportSucceeded, ExportFailed (future integration runtime). |

## Compatibility
Additive only. Existing review audit responses are unchanged. New audit rows appear for field saves (extra FieldValidated/FieldCorrected entries) and for exports. `ExportReviewAuditQueryHandler` gained optional constructor parameters.

## Known limits
- A tenant check on the export recorder follows `DocumentViewerSecurity.HasTenantAccess`, which is currently single-tenant (returns true) until SDK-015, so cross-tenant refusal is not testable yet.
- Entries written before this change have no intent events; history shows only `FieldModified` for them.
