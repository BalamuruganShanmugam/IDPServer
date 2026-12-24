# Server API Map

Status: AS-BUILT, generated from the controllers at commit 6f0fd84

Every route the server exposes, with the permission in its `[Authorize]` attribute. "signed in" means any session. Request and response types: Swagger (`/swagger`) or the controller. Error bodies: SV-FOUNDATION section 3. Schema scope is an extra check that not every document route has (SG-06).

`/health/live`, `/health/ready` and `/health/details` are open.

## /api/v1/admin/audit-logs

AdminAuditLogsController. Spec: SV-AUTH.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | `Admin.Audit.Read` |

## /api/v1/ai

AiSettingsController. Spec: SV-AI.

| Method | Path | Permission |
|---|---|---|
| GET, PUT | `/settings` | `Admin.Ai.Manage` |
| POST | `/settings/test` | `Admin.Ai.Manage` |
| POST | `/settings/models` | `Admin.Ai.Manage` |
| GET | `/usage` | `Admin.Ai.Manage` |

## /api/v1/api-sources

ApiSourcesController. Spec: S-009E.

| Method | Path | Permission |
|---|---|---|
| GET | `/settings` | `Integrations.Read` |
| GET | `/` | `Integrations.Read` |
| GET | `/{id}` | `Integrations.Read` |
| GET | `/{id}/requests` | `Integrations.Read` |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/signing/enable` | `Integrations.Manage` |
| POST | `/{id}/signing/disable` | `Integrations.Manage` |
| POST | `/{id}/api-key/regenerate` | `Integrations.Manage` |
| POST | `/{id}/api-key/revoke-previous` | `Integrations.Manage` |
| POST | `/{id}/hmac-secret/regenerate` | `Integrations.Manage` |
| POST | `/{id}/hmac-secret/revoke-previous` | `Integrations.Manage` |
| POST | `/{id}/enable` | `Integrations.Manage` |
| POST | `/{id}/disable` | `Integrations.Manage` |

## /api/v1/auth

AuthController. Spec: SV-AUTH.

| Method | Path | Permission |
|---|---|---|
| POST | `/login` | open |
| POST | `/logout` | signed in |
| GET | `/session` | signed in |
| POST | `/invitations/inspect` | open |
| POST | `/invitations/accept` | open |
| POST | `/forgot-password` | open |
| POST | `/password-reset/inspect` | open |
| POST | `/reset-password` | open |

## /api/v1/documents

DocumentsController. Spec: SV-DOCUMENTS, S-002R, S-HIST.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | signed in |
| GET | `/{documentId}` | signed in |
| GET | `/repository` | signed in |
| GET | `/recent` | signed in |
| POST | `/upload` | `Documents.Upload` |
| GET | `/{documentId}/classification` | signed in |
| POST | `/{documentId}/classification/override` | `Documents.Classify` |
| GET | `/{id}/ocr` | signed in |
| GET | `/{id}/extraction` | signed in |
| GET | `/{id}/content` | signed in |
| GET | `/{id}/file` | signed in |
| GET | `/{id}/download` | signed in |
| GET | `/{id}/details` | signed in |
| GET | `/{id}/summary` | signed in |
| GET | `/{id}/fields` | signed in |
| GET | `/{id}/history` | signed in |
| POST | `/{id}/reprocess` | `Documents.Classify` |
| POST | `/reprocess` | `Documents.Classify` |
| DELETE | `/{id}` | `Documents.Upload` |
| POST | `/delete` | `Documents.Upload` |
| GET | `/reprocess/candidates` | `Documents.Classify` |
| GET | `/{id}/export/{format}` | signed in |
| GET | `/{id}/history/export/{format}` | signed in |
| GET | `/{id}/viewer-metadata` | signed in |
| GET | `/{id}/workspace` | signed in |
| GET | `/{id}/review-workspace` | signed in |
| GET | `/dashboard-summary` | signed in |

## /api/v1/dashboard

DashboardController. Spec: SV-DOCUMENTS.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | signed in |

## /api/v1/documents

DocumentStatusController. Spec: SV-DOCUMENTS.

| Method | Path | Permission |
|---|---|---|
| GET | `/{documentId}/status` | signed in |

## /api/v1/integrations/email

EmailIntakeController. Spec: S-009 (earlier design).

| Method | Path | Permission |
|---|---|---|
| POST | `/test` | `Integrations.Manage` |
| POST | `/folders` | `Integrations.Manage` |
| POST | `/sources/{id}/activate` | `Integrations.Manage` |
| POST | `/sources/{id}/pause` | `Integrations.Manage` |
| POST | `/sources/{id}/run` | `Integrations.Manage` |
| GET | `/sources/{id}/runs` | `Integrations.Manage` |

## /api/v1/email-sources

EmailSourcesController. Spec: S-009C.

| Method | Path | Permission |
|---|---|---|
| GET | `/settings` | `Integrations.Read` |
| POST | `/oauth/{provider}/start` | `Integrations.Manage` |
| GET | `/oauth/{provider}/callback` | open |
| GET | `/oauth/result` | `Integrations.Manage` |
| GET | `/` | `Integrations.Read` |
| GET | `/{id}` | `Integrations.Read` |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/pause` | `Integrations.Manage` |
| POST | `/{id}/resume` | `Integrations.Manage` |
| POST | `/{id}/poll-now` | `Integrations.Manage` |
| POST | `/{id}/reconnect` | `Integrations.Manage` |
| POST | `/test` | `Integrations.Manage` |
| GET | `/folders` | `Integrations.Manage` |
| GET | `/activity` | `Integrations.Read` |
| POST | `/{id}/simulated-messages` | `Integrations.Manage` |

## /api/v1/integrations/environment-variables

EnvironmentVariablesController. Spec: SV-EXPORT.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | `Integrations.Read` |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |

## /api/v1/exports

ExportsController. Spec: SV-EXPORT.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | `Review.Read` |
| GET | `/{id}` | `Review.Read` |
| GET | `/{id}/history` | `Review.Read` |
| GET | `/{id}/attempts` | `Review.Read` |
| GET | `/api/v1/documents/{documentId}/export-status` | `Review.Read` |
| GET | `/monitoring` | `Review.Read` |
| POST | `/{id}/retry` | `Review.Manage` |

## /api/v1/folder-sources

FolderSourcesController. Spec: S-009D.

| Method | Path | Permission |
|---|---|---|
| GET | `/settings` | `Integrations.Read` |
| GET | `/` | `Integrations.Read` |
| GET | `/{id}` | `Integrations.Read` |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/pause` | `Integrations.Manage` |
| POST | `/{id}/resume` | `Integrations.Manage` |
| POST | `/{id}/check-again` | `Integrations.Manage` |
| POST | `/test` | `Integrations.Manage` |
| GET | `/browse` | `Integrations.Manage` |
| GET | `/api/v1/source-activity` | `Integrations.Read` |

## /api/v1/inbound

InboundController. Spec: S-009E.

| Method | Path | Permission |
|---|---|---|
| POST | `/{sourceId}` | open |
| GET | `/{sourceId}/documents/{documentId}` | open |

## /api/v1/integrations/destinations

IntegrationDestinationsController. Spec: SV-EXPORT.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | signed in |
| GET | `/by-type/{destinationType}` | signed in |
| GET | `/{id}` | signed in |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/test-connection` | `Integrations.Manage` |
| POST | `/test` | `Integrations.Manage` |
| POST | `/sample` | `Integrations.Manage` |
| GET | `/preview-documents` | signed in |
| GET | `/preview-documents/{documentId}` | signed in |
| POST | `/database/discover-columns` | `Integrations.Manage` |
| POST | `/database/tables` | `Integrations.Manage` |
| POST | `/database/inspect` | `Integrations.Manage` |
| GET | `/{id}/inbox` | signed in |
| POST | `/{id}/deliver` | `Integrations.Manage` |
| GET | `/supported-types` | signed in |
| GET | `/supported-delivery-modes` | signed in |

## /api/v1/integrations/sources

IntegrationSourcesController. Spec: S-009 (earlier design).

| Method | Path | Permission |
|---|---|---|
| GET | `/` | signed in |
| GET | `/by-type/{sourceType}` | signed in |
| GET | `/{id}` | signed in |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/test-connection` | `Integrations.Manage` |
| GET | `/supported-types` | signed in |
| GET | `/supported-auth-methods` | signed in |

## /api/v1/analytics

AnalyticsController. Spec: ST-011.

| Method | Path | Permission |
|---|---|---|
| GET | `/summary` | signed in |
| GET | `/timeseries` | `Analytics.Read` |
| GET | `/corrections` | `Analytics.Read` |
| GET | `/sources` | `Analytics.Read` |

## /api/v1/monitor

MonitorController. Spec: ST-011.

| Method | Path | Permission |
|---|---|---|
| GET | `/pipeline` | signed in |
| GET | `/overview` | `Analytics.Read` |
| GET | `/errors` | `Analytics.Read` |

## /api/v1/onedrive

OneDriveController. Spec: S-009 (earlier design).

| Method | Path | Permission |
|---|---|---|
| POST | `/test-connection` | `Integrations.Manage` |
| POST | `/fetch-files` | `Integrations.Manage` |

## /api/v1/processing/jobs

ProcessingStatusController. Spec: SV-PIPELINE.

| Method | Path | Permission |
|---|---|---|
| GET | `/{jobId}/progress` | signed in |

## /api/v1/documents/{documentId:guid}/review

ReviewWorkflowController. Spec: SV-REVIEW section 12 (legacy).

| Method | Path | Permission |
|---|---|---|
| GET | `/` | `Review.Read` |
| POST | `/fields` | `Review.Work` |
| POST | `/save` | `Review.Work` |
| POST | `/approve` | `Review.Work` |
| POST | `/reject` | `Review.Work` |

## /api/v1/reviews

ReviewsController. Spec: SV-REVIEW.

| Method | Path | Permission |
|---|---|---|
| GET | `/` | `Review.Read` |
| GET | `/stats` | `Review.Read` |
| GET | `/{reviewId}/audit` | `Review.Audit.Read` |
| GET | `/{reviewId}/history` | `Review.Audit.Read` |
| GET | `/{reviewId}/audit/export` | `Review.Audit.Read` |
| GET | `/{reviewId}/workspace` | `Review.Read` |
| POST | `/{reviewId}/validate` | `Review.Work` |
| POST | `/{reviewId}/lock` | `Review.Work` |
| POST | `/{reviewId}/unlock` | `Review.Work` |
| POST | `/{reviewId}/lock/heartbeat` | `Review.Work` |
| POST | `/{reviewId}/draft` | `Review.Work` |
| POST | `/{reviewId}/approve` | `Review.Work` |
| POST | `/{reviewId}/reject` | `Review.Work` |
| POST | `/{reviewId}/assign` | `Review.Assign` |
| POST | `/{reviewId}/reassign` | `Review.Assign` |

## /api/v1/admin

SchemaAdminController. Spec: SV-SCHEMA.

| Method | Path | Permission |
|---|---|---|
| GET | `/packages` | `Schema.Manage` |
| GET | `/packages/{packageId}` | `Schema.Manage` |
| POST | `/packages/bulk-enable` | `Schema.Manage` |
| POST | `/packages/bulk-disable` | `Schema.Manage` |
| POST | `/packages/bulk-archive` | `Schema.Manage` |
| POST | `/packages/bulk-restore` | `Schema.Manage` |
| GET | `/packages/archived` | `Schema.Manage` |
| DELETE | `/packages/{packageId}/purge` | `Schema.Manage` |
| GET | `/system/stats` | `Schema.Manage` |
| GET | `/system/health` | `Schema.Manage` |
| POST | `/system/maintenance` | `Schema.Manage` |
| GET | `/users/{userId}/packages` | `Schema.Manage` |
| POST | `/packages/{packageId}/ownership` | `Schema.Manage` |

## /api/v1/schema-packages

SchemaPackagesController. Spec: SV-SCHEMA.

| Method | Path | Permission |
|---|---|---|
| POST | `/` | `Schema.Manage` |
| GET | `/` | `Schema.Read` |
| GET | `/{packageId}` | `Schema.Read` |
| GET | `/{packageId}/schema` | `Schema.Read` |
| PUT | `/{packageId}/schema` | `Schema.Manage` |
| POST | `/{packageId}/schema/impact` | `Schema.Manage` |
| GET | `/{packageId}/usage` | `Schema.Read` |
| GET | `/reprocessing` | `Schema.Read` |
| GET | `/{packageId}/schema/rules` | `Schema.Read` |
| PUT | `/{packageId}/schema/rules` | `Schema.Manage` |
| POST | `/{packageId}/validate/rules` | `Schema.Read` |
| POST | `/{packageId}/schema/fields` | `Schema.Manage` |
| PATCH, DELETE | `/{packageId}/schema/fields/{fieldId}` | `Schema.Manage` |
| GET | `/{packageId}/classifier` | `Schema.Read` |
| PUT | `/{packageId}/classifier` | `Schema.Manage` |
| POST | `/{packageId}/classifier/keywords` | `Schema.Manage` |
| PATCH, DELETE | `/{packageId}/classifier/keywords/{keywordId}` | `Schema.Manage` |
| POST | `/{packageId}/classifier/patterns` | `Schema.Manage` |
| DELETE | `/{packageId}/classifier/patterns/{patternId}` | `Schema.Manage` |
| POST | `/{packageId}/classifier/rules` | `Schema.Manage` |
| PATCH, DELETE | `/{packageId}/classifier/rules/{ruleId}` | `Schema.Manage` |
| PATCH | `/{packageId}/classifier/llm` | `Schema.Manage` |
| GET | `/{packageId}/mapping` | `Schema.Read` |
| PUT | `/{packageId}/mapping` | `Schema.Manage` |
| POST | `/{packageId}/mapping/entries` | `Schema.Manage` |
| DELETE, PATCH | `/{packageId}/mapping/entries/{entryId}` | `Schema.Manage` |
| POST | `/{packageId}/mapping/destinations` | `Schema.Manage` |
| GET | `/{packageId}/validation` | `Schema.Read` |
| PUT | `/{packageId}/validation` | `Schema.Manage` |
| GET | `/{packageId}/validation/configuration` | `Schema.Read` |
| GET | `/{packageId}/designer` | `Schema.Read` |
| PUT | `/{packageId}/designer` | `Schema.Manage` |
| GET | `/{packageId}/validation/client` | `Schema.Read` |
| PUT | `/{packageId}/validation/client` | `Schema.Manage` |
| POST | `/{packageId}/validation/rules` | `Schema.Manage` |
| DELETE, PATCH | `/{packageId}/validation/rules/{ruleId}` | `Schema.Manage` |
| POST | `/{packageId}/validate` | `Schema.Read` |
| GET | `/{packageId}/test-assets` | `Schema.Read` |
| PUT | `/{packageId}/test-assets` | `Schema.Manage` |
| POST | `/{packageId}/test-assets/cases` | `Schema.Manage` |
| PATCH, DELETE | `/{packageId}/test-assets/cases/{caseId}` | `Schema.Manage` |
| GET | `/{packageId}/test-assets/files` | `Schema.Read` |
| POST | `/{packageId}/test-assets/files` | `Schema.Manage` |
| GET | `/{packageId}/test-assets/files/{fileName}` | `Schema.Read` |
| POST | `/{packageId}/test-assets/run` | `Schema.Read` |
| GET | `/{packageId}/test-assets/results` | `Schema.Read` |
| GET | `/{packageId}/readme` | `Schema.Read` |
| PUT | `/{packageId}/readme` | `Schema.Manage` |
| GET | `/{packageId}/documentation` | `Schema.Read` |
| PUT | `/{packageId}/documentation` | `Schema.Manage` |
| GET | `/{packageId}/documentation/sections/{section}` | `Schema.Read` |
| PATCH | `/{packageId}/documentation/sections/{section}` | `Schema.Manage` |
| POST | `/{packageId}/documentation/preview` | `Schema.Read` |
| PUT, DELETE | `/{packageId}` | `Schema.Manage` |
| POST | `/{packageId}/duplicate` | `Schema.Manage` |
| GET | `/{packageId}/duplicate/template` | `Schema.Read` |
| POST | `/{packageId}/duplicate/advanced` | `Schema.Manage` |
| POST | `/{packageId}/enable` | `Schema.Manage` |
| POST | `/{packageId}/disable` | `Schema.Manage` |
| POST | `/{packageId}/reset` | `Schema.Manage` |
| POST | `/{packageId}/restore` | `Schema.Manage` |
| GET | `/{packageId}/export` | `Schema.Read` |
| POST | `/{packageId}/export/configure` | `Schema.Read` |
| POST | `/{packageId}/export/validate` | `Schema.Read` |
| GET | `/{packageId}/export/download` | `Schema.Read` |
| POST | `/import/configure` | `Schema.Manage` |
| POST | `/import/analyze` | `Schema.Manage` |
| POST | `/import/conflicts` | `Schema.Manage` |
| POST | `/import/validate` | `Schema.Manage` |
| POST | `/import` | `Schema.Manage` |

## /api/v1/sftp-sources

SftpSourcesController. Spec: S-009F.

| Method | Path | Permission |
|---|---|---|
| GET | `/settings` | `Integrations.Read` |
| GET | `/` | `Integrations.Read` |
| GET | `/{id}` | `Integrations.Read` |
| POST | `/` | `Integrations.Manage` |
| PUT, DELETE | `/{id}` | `Integrations.Manage` |
| POST | `/{id}/pause` | `Integrations.Manage` |
| POST | `/{id}/resume` | `Integrations.Manage` |
| POST | `/{id}/poll-now` | `Integrations.Manage` |
| POST | `/test` | `Integrations.Manage` |

## /api/v1/admin/users

UsersController. Spec: SV-AUTH.

| Method | Path | Permission |
|---|---|---|
| GET, POST | `/` | `Admin.Users.Manage` |
| GET | `/schema-options` | `Admin.Users.Manage` |
| GET, PUT, DELETE | `/{id}` | `Admin.Users.Manage` |
| POST | `/{id}/disable` | `Admin.Users.Manage` |
| POST | `/{id}/enable` | `Admin.Users.Manage` |
| POST | `/{id}/resend-invitation` | `Admin.Users.Manage` |
| POST | `/{id}/invitation-link` | `Admin.Users.Manage` |
| POST | `/{id}/reset-password` | `Admin.Users.Manage` |
| POST | `/{id}/password-reset-link` | `Admin.Users.Manage` |

## /api/v1/tenants

TenantsController. Spec: sample data.

| Method | Path | Permission |
|---|---|---|
| GET | `/current` | signed in |
| GET | `/{tenantId}` | signed in |
| GET | `/dashboard` | signed in |

## /api/v1/processing

ProcessingController. Spec: sample data.

| Method | Path | Permission |
|---|---|---|
| GET | `/ocr` | signed in |
| GET | `/extraction` | signed in |
| GET | `/stages` | signed in |

## /api/v1/review

ReviewController. Spec: sample data.

| Method | Path | Permission |
|---|---|---|
| GET | `/queue` | signed in |
| GET | `/workbench` | signed in |
| POST | `/approvals` | signed in |

## /api/v1/admin

AdminController. Spec: sample data.

| Method | Path | Permission |
|---|---|---|
| GET | `/summary` | signed in |
| GET | `/health` | signed in |
