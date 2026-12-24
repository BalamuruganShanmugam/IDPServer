# Server Known Gaps

Differences between the server code and the specified or expected behaviour, found by reading the source at commit 6f0fd84 (2026-12-23). Nothing was fixed and none was reproduced in a running server. Confirm an item before changing code. When one is fixed, delete its row and update the leaf spec. Client gaps: `Client-Known-Gaps.md` in bold-idp.

Paths are under `src/`. "Api", "App" and "Infra" stand for `BoldIdp.Api`, `BoldIdp.Application` and `BoldIdp.Infrastructure`.

## High

| ID | Gap | Where | Effect |
|---|---|---|---|
| SG-01 | Reject requires `notes`; the client sends only a reason | App `Reviews/Validation/ReviewRequestValidators.cs` `RejectReviewRequestValidator`; `Review.Reject` | Every reject from the review screen is refused with 400. Decide which side changes |
| SG-02 | Preview documents are looked up under the integrations tenant, but reviews and documents are stored under the default tenant | Api `Controllers/IntegrationDestinationsController.cs` `PreviewDocuments`, `PreviewDocument` | The list is always empty; the destination wizard only ever shows sample data |
| SG-03 | The AI key reference `env:NAME` is resolved under the default tenant; variables are stored under the integrations tenant | App `Ai/AiSettingsService.cs` `ResolveConnectionAsync` | A key kept in an environment variable is "not found". SFTP and IMAP try both tenants (`SftpSourceService.ResolvePasswordAsync`) |
| SG-04 | Validator failures outside `/reviews` become 500 | Api `Middlewares/Middlewares.cs` `GlobalExceptionMiddleware`; App `Application.cs` `ValidationBehavior` | An unsupported upload type, or an override without a reason, shows "An unexpected error occurred". The client sends no reason, so classification override always fails |
| SG-05 | Email, folder and SFTP sources are kept in memory unless email runs in Live mode or file storage is set, also when a database is configured | Infra `EmailIntake/EmailIntakeInfrastructureRegistration.cs` | Sources, saved credentials and import ledgers are lost on restart; with "leave file" files may be imported again |
| SG-06 | Schema scope is checked for lists, document details and the legacy review only | `IDocumentScopedRequest` in App `Documents.cs`; Api `Controllers/Controllers.cs` | A user limited to some schemas can read files, fields and data of any document by id, and reprocess, override or delete it with the matching permission |
| SG-07 | Classification override moves the document to Processing without queuing a job or closing the review | App `Documents.cs` `OverrideDocumentClassificationCommandHandler` | The document stays in Processing and cannot be reprocessed or deleted until a restart. Hidden today by SG-04 |
| SG-20 | Destinations return `configurationJson` as stored, to any signed-in user | Api `IntegrationDestinationsController.MapToResponse`, class-level `[Authorize]` | Typed secrets are readable. S-009 requires masking and `Integrations.Read` |

## Medium

| ID | Gap | Where | Effect |
|---|---|---|---|
| SG-08 | The classifier scores all schema fields instead of the ticked ones, and ignores regex patterns, phrases, weights and confidence rules | App `Processing/ClassificationEngine.cs` `Score` | Unticking a field in the designer changes nothing; the class comment says otherwise |
| SG-09 | Auto approval ignores failing rules and `requireManualReview` | App `Processing/BackgroundDocumentProcessor.cs` `MatchSaveAndReviewAsync`, `Reviews/Creation/AutoApprovalEvaluator.cs` | A document can skip a review the schema asks for. The evaluator's comment excludes rules on purpose; the setting is not mentioned |
| SG-10 | The uploader is taken from the form field `UserId` | Api `Controllers/Controllers.cs` `Upload` | Wrong or forged uploader; the web client always sends a fixed mock id |
| SG-11 | `X-Tenant-Id` is trusted for environment variables and for destination tests and samples | Api `ResolveTenantId` in both controllers | Contradicts ST-001 R2 |
| SG-12 | Changes to destinations, environment variables, email, folder and SFTP sources write no audit event | controllers and services of those areas | S-009 requires them |
| SG-13 | Document lists load every document and filter in memory | App `Documents.cs` list handlers | Slow with many documents; `/documents/repository` returns all of them |
| SG-14 | `ViewerContextResolver` tests the role "Reviewer", which does not exist | Api `Services/ViewerContextResolver.cs` | Review operators and supervisors get `canDownload` and `canReview` false and cannot export history. `/download` is open to all |
| SG-15 | `GET /reviews/reviewers` is missing | Api `Controllers/ReviewsController.cs` | The client can assign a review only to the signed-in user |
| SG-16 | Writes use a fixed 20 minute inactivity limit | Domain `Reviews/Review.cs` `EnsureCanWrite` | A longer `Review:Lock:InactivityTimeoutSeconds` is not honoured by draft, approve and reject |
| SG-17 | Any id is accepted as a reviewer | Infra `Repositories/InMemory/DefaultReviewCreationProviders.cs` `PlaceholderReviewerRoleLookup` | A review can be assigned to an unknown or disabled user |
| SG-18 | The legacy review API rejects and saves without the review aggregate (approving was fixed, 0001) | App `Documents.cs`, Api `ReviewController.cs` | Open review left behind, no rules, no lock, no export |
| SG-19 | Automatic approval creates no job for paused destinations | App `Exports/CreateExportJobHandler.cs` `HandleAutoApprovedAsync` | Those documents are never sent after resume, unlike reviewed ones |
| SG-21 | Deleting an environment variable checks only destinations | App `Integrations/EnvironmentVariableService.cs` | Email, SFTP or AI connections break |
| SG-22 | A stale destination `version` is not turned into 409 | Api `IntegrationDestinationsController.UpdateDestination` | The caller gets 500 |

## Low

| ID | Gap | Where |
|---|---|---|
| SG-23 | DOC and DOCX are accepted by upload, but nothing converts them for OCR or viewing | App `Documents.cs` validator |
| SG-24 | Problem type URLs use `https://api.example.com/problems/` | App `Reviews/Errors/ReviewProblemDetails.cs` |
| SG-25 | `deploy/DEPLOYMENT.md` says a development key is used when the secret key is missing; outside development the server refuses | documentation |
| SG-26 | Sample controllers for `/processing/ocr`, `/extraction`, `/stages`, `/review/*`, `/tenants/*`, `/admin/summary`, `/admin/health` are still served | Api `MockContracts/MockContractControllers.cs` |
| SG-27 | A temporary diagnosis writes the extractor's raw output to disk in Development | Infra `Infrastructure.cs` |
| SG-28 | `/integrations/sources`, `/integrations/email` and `/onedrive` are an earlier intake design next to the current source APIs | their controllers |

## Specified but not built

| Item | Specified in |
|---|---|
| SharePoint, OneDrive, Google Drive, S3 and Azure Blob as polled sources; mobile links | S-009 |
| Data lake, analytics and webhook-signed destinations; exponential backoff between attempts | S-009 |
| Connection enabled only after a successful test; `Integration.Test` and `Integration.Secret` permissions | S-009 |
| Per-tenant review thresholds | S-004R 1.8 |
| Multi-tenancy | SDK-015 |
