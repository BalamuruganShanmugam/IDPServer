# Server Code Map

From a file, route or symptom to the leaf spec, at commit 6f0fd84. Ids are resolved in `openspec/specs/INDEX.md`. Defects: `Server-Known-Gaps.md`. Endpoints: `Server-Api-Map.md`.

## 1. Folder to spec

| Path under `src/` | Spec |
|---|---|
| `BoldIdp.Server/ServerApp.cs`, `Authentication/`, `Middlewares/`, `Configuration/`; `BoldIdp.Api/Program.cs` only starts it | SV-FOUNDATION |
| `BoldIdp.Infrastructure/Persistence/`, `Queues/`, `Repositories/` | ST-002, SV-FOUNDATION sections 5 and 6 |
| `BoldIdp.Infrastructure/Storage/` | SV-FOUNDATION section 7 |
| `BoldIdp.Application/DefaultTenant.cs` | ST-001 |
| `BoldIdp.Application/Identity/` | SV-AUTH; `RolePermissionMap`, `PermissionScopes`, `SchemaScopeResolver` are S-MR |
| `BoldIdp.Application/Documents.cs`, `MappingProfiles.cs` | SV-DOCUMENTS |
| `BoldIdp.Application/RepositoryInvestigation.cs` | S-002R; history S-HIST |
| `BoldIdp.Application/Processing/`, `Extraction/` | SV-PIPELINE; `DocumentReprocessService`, `DocumentDeleteService` are SV-DOCUMENTS |
| `BoldIdp.Infrastructure/Syncfusion*.cs`, `OcrGridPages.cs`, `ScannedPdfPages.cs`, `PdfTextLayerReader.cs` | SV-PIPELINE |
| `BoldIdp.Application/Ai/`, `BoldIdp.Infrastructure/Ai/` | SV-AI |
| `BoldIdp.Application/Reviews/`, `BoldIdp.Domain/Reviews/` | SV-REVIEW; `Creation/AutoApprovalEvaluator.cs` is SV-PIPELINE |
| `BoldIdp.Application/SchemaPackages/`, `BoldIdp.Domain/SchemaPackages/` | SV-SCHEMA |
| `BoldIdp.Application/Exports/`, `Integrations/`, `BoldIdp.Infrastructure/Integrations/`, `Connectors/` | SV-EXPORT |
| `EmailIntake/`, `FolderIntake/`, `ApiIntake/`, `SftpIntake/` in every project | S-009C, S-009D, S-009E, S-009F |
| `BoldIdp.Application/Monitoring/` | ST-011 |

## 2. Symptom to starting point

| Symptom | Start at |
|---|---|
| 500 where 400 was expected | SV-FOUNDATION section 3 |
| 404 for an object that exists | schema scope (S-MR), or the wrong tenant id (SV-FOUNDATION section 4) |
| Document stuck in Processing | job row and lease (SV-FOUNDATION section 6); classification override (SG-07) |
| Document Failed | history entry `ProcessingFailed`, SV-PIPELINE section 1 |
| Wrong document type | SV-PIPELINE section 4; history shows source Engine, Ai or ManualOverride |
| Field empty although on the page | SV-PIPELINE sections 3 and 5: was it read, was its label matched |
| Two values, wrong one shown | `BestValue`, SV-REVIEW section 4 |
| Highlight too large or misplaced | `OcrLineLocator` |
| Document approved without review | SV-PIPELINE section 6 |
| Approve refused | 422 `code`, SV-REVIEW section 7 |
| 409 on a review write | stale `rowVersion`; a lock grant or save changed it |
| 423 | `reason`, SV-REVIEW section 5 |
| Review disappeared from the queue | Superseded by a schema change or reprocess |
| Schema save refused | table in SV-SCHEMA section 2 |
| No export after completion | SV-EXPORT section 1: existing job, paused destination, rule block |
| Export fails | attempts of the job; connector message |
| Sources gone after a restart | `Database:Provider` is `InMemory`; stores in Infra `Repositories/Database/DatabaseIntakeSourceStores.cs` |
| Secret "not found" or unreadable | tenant (SG-03) or changed encryption key |
| A role change has no effect | `AuthenticationCache`, up to 15 s on another instance |

## 3. Before changing shared code

| File | Also check |
|---|---|
| `DocumentContext.TransitionTo` | pipeline, review drain, reprocess, override, backfill |
| `Review.cs` | stored names (ST-002 rules), audit mapper, workspace, export |
| `ReviewFieldStructure.Place` | workspace, rules, best value, export payload, monitoring |
| `ValidationRuleEngine` | review creation, workspace, approve, export block |
| `SchemaChangeAnalyzer` | reprocessing, destination mappings, client impact dialog |
| `StructuredPayload`, `PayloadFieldMapper` | data export, all dispatchers, client preview |
| `RolePermissionMap` | client `testRoleSwitch.ts` and Roles page |
| Any stored property | `StoredPayloadCompatibilityTests`, a migration for both engines |
