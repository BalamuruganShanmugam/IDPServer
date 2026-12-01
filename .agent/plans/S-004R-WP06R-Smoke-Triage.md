# WP-S004R-06R — ApiSmokeTests triage

Verified: the same 5 tests fail on the WP-05R commit (before WP-06). Not caused by WP-06. Owner: document-pipeline team (pre-S-004R).

| Test | Symptom | Root cause | Category |
|---|---|---|---|
| Upload_Endpoint_Should_Return_Extraction_State | 500 | Upload validator rejects the test's `sample.pdf` (content type from the multipart part is not a supported type; ValidationException "uploaded file type is not supported") surfaces as 500 | C |
| Uploaded_Document_Should_Open_Review_Workspace | 500 | Same upload validation failure | C |
| Status_Endpoint_Should_Return_Flat_Status_Dto | 404 | Seeded document lookup by id returns not found (seed/route mismatch in the old document API) | C |
| Review_Workspace_Endpoint_Should_Return_Aggregated_Sections | 403 | Old `/documents/{id}/review-workspace` forbids the default placeholder principal | C |
| Viewer_Workspace_Endpoint_Should_Return_Highlight_Summary | missing JSON property | Old viewer response shape differs from the test | C |

Risk: low for S-004R; none touch `/reviews/*`. None are Category A. Causes for 404/403/shape rows are inferred from symptoms, not debugged further. Fixing them is out of scope for 06R.
