# Schema Packages

Spec format: leaf-v3
Specification ID: SV-SCHEMA
Domain: schema-management
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

Storing, editing, importing and applying schema packages. Client: S-005R in bold-idp. `openspec/S005R-document-classification-lifecycle-foundation/spec.md` is the original plan; its status text ("not started") is out of date.

Code: `src/BoldIdp.Domain/SchemaPackages/`, `src/BoldIdp.Application/SchemaPackages/`, `SchemaPackagesController`, `SchemaAdminController`.

## 1. Package

Metadata, schema (fields and expression rules), classifier, validation rules and review settings, mappings, tests, documentation.

- Sources: System (built in, code-defined in `SystemSchemaPackageLibrary`), Imported, TenantDefined. System packages can be edited and reset, not deleted.
- `packageVersion` rises with every content change, `schemaVersion` also when the fields change. Enabling and disabling change neither.
- Names are unique among packages that are not archived. Several enabled packages may share a document type; classification then prefers custom, then latest.
- Archive is a soft delete that disables. Restore brings it back disabled. Purge is under `/admin/packages`.
- Every field gets a permanent `id` on save. Clients must send it back.

## 2. Saving

`PUT /{id}/schema`, `/classifier`, `/validation`, `/mapping` and the finer endpoints all run `SaveArtifactCommandHandler`:

| Check | Answer |
|---|---|
| `If-Match` missing | 428 |
| Version differs | 412 |
| Archived | 409 |
| Invalid content, such as two fields with the same name (ignoring case) or a confidence threshold outside 50 to 100 | 422 with a list |
| Field removed, renamed or retyped while documents of the schema exist, without `X-Confirm-Breaking-Changes: true` | 409, breaking change |
| Same content | 200, no new version |

The package's own mapping, rules, tests and classification fields follow renamed and removed fields, so they never block a save.

New packages start enabled, with one field `DocumentNumber` and the name as keyword.

## 3. What a schema change does

`SchemaChangeAnalyzer` compares by field id. Without ids, one removed and one added field of the same type under the same parent count as a rename, unless listed in `notRenamed`.

`SchemaChangeService.ApplyAsync`, after the save:
1. Destination mappings follow the change. A renamed field keeps its old outgoing name or column, so receivers see no difference.
2. Open reviews of the schema are closed as Superseded, also when someone is editing, and the documents are matched again without OCR. Completed documents are not touched.

Any field change triggers this, also aliases, thresholds, required, display name and expression rules. Classifier and validation-rule saves do not. The counts come back in `X-Destinations-Updated` and `X-Documents-Reprocessing`. `POST /schema/impact` shows the same in advance.

## 4. Fields and rules

- Data types: string, number, decimal, integer, date, boolean, currency, table, address, array, object. The client offers fewer (S-005R).
- `ValidationRuleEngine` runs required, pattern, length, min, max, range, date, list, minimum confidence, column totals, and the table rules `minRows`, `maxRows`, `rowFormula`; plus the schema's expression rules. `crossField` and other custom rules are stored, not run.
- A rule on a column runs per row. A required table without rows is an error. A rule whose field has no value is reported as not evaluated, except required.
- Review settings: `requireManualReview`, `highlightFailedFields`, `blockExportOnValidationFailure`.

## 5. Classifier settings and their effect

| Setting | Used by classification |
|---|---|
| `keywords` | yes, 0.5 each, weight ignored |
| `minimumMatchScore` (same value as `threshold`) | yes |
| `autoAssignSchema`, LLM escalation threshold | yes |
| `classificationFields.enabled`, `weight` | no effect in practice (SG-08) |
| `regexPatterns`, `examplePhrases`, confidence rules | stored only |

## 6. Import and export

Zip up to 2 MB per request. Limits in `Processing:SchemaPackage:Limits`: 50 files, 256 KB per file, 1 MB in total, JSON depth 32, regex 256 characters with a time limit. Paths, duplicates and unknown files are refused. Identity, source and dates in the file are ignored; a taken name becomes "X Copy". An import is enabled only when no other enabled package has its document type.

## 7. Endpoints without a client

Field-, keyword-, pattern-, rule- and entry-level edits, `designer`, `validation/client`, tests, README, documentation, advanced duplicate, import steps, and all of `/admin/packages` and `/admin/system`. They work, but no screen uses them. `/admin/system/maintenance` and ownership transfer need only `Schema.Manage`.

## Acceptance Criteria

- AC-1 A save based on an old version never overwrites a newer one.
- AC-2 A rename does not change what destinations receive.
- AC-3 A completed document is never reprocessed by a schema change.

Tests: `SchemaPackages*ApiTests`, `SchemaPackageArtifactContractTests`, `ClientContractRoundTripTests` in `tests/BoldIdp.IntegrationTests/`; schema tests in `tests/BoldIdp.UnitTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-29 | T-remove-never-send-ai | not assigned | feature | Removed `neverSendToAi` from classifier.json: a document type can no longer be kept out of AI. Tests NOT RUN | 5 |
| 2026-12-30 | T-901 | not assigned | change | `requireManualReview` is removed from the review settings; it is ignored when sent or stored | 4 |
| 2026-12-30 | TBD | not assigned | bugfix | A save accepted two top-level fields with the same name and a confidence threshold outside 50 to 100 | 2 |
| 2026-12-31 | T-901 | not assigned | change | `requireManualReview` is back in the review settings, on for new schemas | 4 |
