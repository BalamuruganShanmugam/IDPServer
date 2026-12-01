# Smoke test ownership register (WP-S004R-07R)

All 5 failures pre-date S-004R work packages (verified failing at WP-05R). None touch `/api/v1/reviews/*`.

| Failure | Subsystem | Owner | Severity | Target package | Expected resolution |
|---|---|---|---|---|---|
| Upload_Endpoint_Should_Return_Extraction_State | Document upload API | Document-pipeline team | Medium (validation failure returned as 500) | Outside S-004R: new document-pipeline task | Map the validation exception to 400 and/or fix the test content type |
| Uploaded_Document_Should_Open_Review_Workspace | Document upload API | Document-pipeline team | Medium | same | same |
| Status_Endpoint_Should_Return_Flat_Status_Dto | Document status API | Document-pipeline team | Low | same | Fix seed/route mismatch (inferred) |
| Review_Workspace_Endpoint_Should_Return_Aggregated_Sections | Legacy document review-workspace | Document-pipeline team | Low | WP-S004R-11 hardening to decide on removal (spec §2.10) | Fix permissions in test or retire the route |
| Viewer_Workspace_Endpoint_Should_Return_Highlight_Summary | Legacy viewer API | Document-pipeline team | Low | WP-S004R-11 | Align test or retire |

Owner names are team-level; no individual assignment evidence exists in the repository. Causes of rows 3–5 are inferred.
