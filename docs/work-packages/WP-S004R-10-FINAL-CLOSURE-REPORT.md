# WP-S004R-10 Final Closure Report

Specification: S-004R · Work package: WP-S004R-10 Audit Trail · Scope: closure of the findings from the post-remediation architecture gate review.

## 1. Findings Fixed

| Finding | Resolution |
|---|---|
| R4 Replay/revert validation | New `ReviewAuditReplay` (`Application/Reviews/Audit/ReviewAuditReplay.cs`). It rebuilds per-field state from `FieldModified` entries, orders them by `OccurredAt` then `Sequence`, flags reverts, and reports continuity violations (a "before" value that differs from the previous "after"). |
| F1 Startup validation | New `AuditIntegrityOptionsValidator`, registered with `ValidateOnStart()`. It rejects: no key, empty key, non-base64 key, key shorter than 32 bytes, and an unknown or missing `ActiveKeyId`. `AllowEphemeralKey` is only honoured when set explicitly. |
| R5 Event coverage | `ReviewAuditEventCoverageTests`: one test per event (10). It maps the event, checks the type, actor and metadata, then signs and verifies. A reflection guard test fails if a new `ReviewDomainEvent` type is added without a test. |
| OpenAPI | `Audit_Schema_Exposes_Actor_Name_Role_Changes_And_Context` asserts the generated document contains the actor `id`/`name`/`role`, `changes` (before/after), `context` (`correlationId`/`ipAddress`), `fieldChanges`, and `signature`/`signatureKeyId`. |
| Legacy signature `v1` | Option B, see section 5. |
| Integration suite | 5 failures investigated and documented, see below. They are not fixed. |

## 2. Tests Added
- `ReviewAuditReplayTests` (6): single field, multiple fields, revert, chronological ordering (input reversed), complete lifecycle, and broken-continuity detection.
- `ReviewAuditEventCoverageTests` (11): 10 events plus the completeness guard.
- `AuditIntegrityOptionsValidatorTests` (10): a valid config, missing, empty, weak and non-base64 keys, an unknown or missing active key, the explicit ephemeral key, and two `ValidateOnStart` runs (valid config starts, invalid config throws `OptionsValidationException`).
- `ReviewOpenApiTests`: 1 new schema test.

## 3. Validation Evidence
`dotnet test` on the whole solution:
- Unit tests: 469 passed, 0 failed (was 443).
- Architecture tests: 2 passed, 0 failed.
- Integration tests: 113 passed, 5 failed. All 5 are in `ApiSmokeTests` (see below). The 5 failures are the same ones that failed before this work.

I did not run the repository's `harness.py` gates or the Context Gate in this session. The result above comes from `dotnet test` only.

### Integration failures: root cause (all pre-existing, none in the audit trail)
| Test | Observed | Classification |
|---|---|---|
| `Upload_Endpoint_Should_Return_Extraction_State` | HTTP 500 | **Test defect.** The multipart part has no content type, and `UploadDocumentCommandValidator` rejects it ("The uploaded file type is not supported"). |
| `Uploaded_Document_Should_Open_Review_Workspace` | HTTP 500 | **Test defect.** Same cause. |
| `Upload_Endpoint_Should_Return_Extraction_State` (after fixing the content type) | `documentStatus` is `Queued`, test expects `Processing` | **Test is stale** against the current upload behaviour. Looks like asynchronous processing was introduced after the test was written; this is an inference, not confirmed from git history. |
| `Status_Endpoint_Should_Return_Flat_Status_Dto` | 404 | **Existing defect (DI split).** There are two `IDocumentRepository` interfaces (`Domain` and `Application.Abstractions`), each with its own in-memory singleton. The test seeds the Domain one, while the status handler reads the Abstractions one, so the document is never found. This is a suspected cause; I saw the two interfaces and registrations but did not confirm the 404 by changing the DI. |
| `Review_Workspace_Endpoint_…`, `Viewer_Workspace_Endpoint_…` | 403 | **Test data vs. rules.** The seeded document is `Completed`, but `CanOpenWorkspace` requires `ReviewRequired` at `ExtractionCompleted`. The rules and the test fixture disagree. |

I tried the content-type fix for the two upload tests. It was enough to turn the 500s into a different assertion failure (`Queued`), so I reverted it rather than leave a half-fix.

**Readiness statement:** the integration suite is not green and these failures are unresolved. Full readiness is not claimed. They are outside the audit trail's code, but they need an owner in a separate work package.

## 4. OpenAPI Validation
The generated `/swagger/v1/swagger.json` (OpenAPI 3.1) is asserted by a test to contain `ReviewAuditEntryDto`, `ReviewAuditActorDto`, `ReviewAuditContextDto` and `ReviewAuditChangeDto` with the properties listed in section 1. The existing `ReviewOpenApiTests` still pass (operation ids, removed endpoints).

## 5. Signature Strategy: Option B (retire v1)
- `v1` was the signature version of the code written earlier in this work package. Audit storage is the in-memory repository only (`InMemoryReviewAuditRepository`), so no `v1` entries were ever persisted. Nothing in production or any shipped environment carries a `v1` signature.
- The payload version is now `v2` (adds the typed `FieldId`). Only `v2` is signed or verified. `v1` verification is **not** supported.
- Consequence: any `v1`-signed entry (for example one held in a process that stayed running across the upgrade) would fail verification. That is acceptable only because the store is in-memory.
- **Rule for the future persistent store:** the payload version must be stored with each entry, and verification must dispatch on it. Changing the signed payload requires a new version value and an explicit decision on older versions.

## 6. Gate Recommendation
**APPROVED_WITH_REMEDIATION.**

Closed in this package: R1 to R8, F1, per-event coverage, OpenAPI coverage and the signature decision.

Why it is not `APPROVED_FOR_NEXT_WORK_PACKAGE`: the approval rule says no missing tests and no unexplained failures. The 5 integration failures are now explained but not fixed, so I am not asserting a green suite. If the gate owner accepts them as out of scope for WP-S004R-10 (they are in the document-ingestion and review-workspace area), the audit trail itself meets every criterion and the recommendation can be upgraded.

Remaining items, none in the audit trail:
1. Unify the two `IDocumentRepository` registrations (status 404).
2. Update the stale smoke tests: the upload content type and status, and the seeded document state for the workspace.
3. Persist and dispatch the signature version when a durable audit store is built.
