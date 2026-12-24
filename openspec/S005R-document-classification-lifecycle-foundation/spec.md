# S005R Enterprise Document Classification, Schema Package & Lifecycle Foundation

> Original plan, since implemented. "Current state" and "not started" below describe the time of writing. Current behaviour: SV-PIPELINE, SV-SCHEMA and SV-DOCUMENTS in `openspec/specs/INDEX.md`.

| Field | Value |
|---|---|
| Specification ID | S005R (repository forms: `S005R` in folders/WP names, `S-005R` in prose) |
| Status | APPROVED FOR PLANNING (see `governance-report.md`; open decisions D1–D5 gate implementation start, not planning) |
| Priority | P0 |
| Scope | Server side only. No client changes. |
| Owner module | Application (processing, backfill), Domain (metadata, status), Contracts (DTO enhancement) |
| Depends on | S-002R (repository investigation), S-004R (review experience), `openspec/specs/audit-history`, `openspec/specs/default-tenant` |
| Blocks | Enterprise Schema Foundation (package registry runtime, field definitions, validation rules, dynamic forms, workflow routing) |
| Refinement | R1 - Schema-driven classification architecture (this revision); implementation has not started |

## 1. Purpose

Make document type, classification confidence and schema metadata (name and version) **persisted, authoritative metadata**, produced **once during processing** by a platform-owned classification architecture (the extraction provider supplies raw extraction only), and make `Document.Status` the **single canonical lifecycle state**. Repository, Review Queue and Viewer consume persisted values and never classify on demand.

Target flow (architecture refinements R1, R2):

```text
Upload -> OCR -> ExtractDataAsJson() (once)
  -> Normalized Extraction Result
  -> Classification Engine -> Classification Result (DocumentType, ClassificationConfidence, MatchedSchema, ClassificationTimestamp)
  -> Schema Resolution -> Schema Metadata (SchemaName, SchemaVersion, SchemaSource)
  -> Schema Package (System Package Library: classifier, schema, mappings, tests, docs; contract level)
  -> Persist -> Lifecycle
```

### 1.1 Ownership principles
1. **Extraction provider owns** OCR, text, key-value, table and entity extraction only.
2. **Application owns** document classification, schema matching and resolution, validation contracts, lifecycle decisions, review-determination contracts and workflow extension points.
3. **Client owns** schema configuration and administration, field and rule configuration, visualization. None of these is implemented in S005R.
4. **Classification is never vendor-owned.** Replacing Syncfusion with Azure AI Document Intelligence or ABBYY changes only the provider adapter that maps into the Normalized Extraction Result.

## 2. Background (verified against the repository)

| Area | Current state | Gap |
|---|---|---|
| Lifecycle | `DocumentStatus`: Uploaded, Processing, ReviewRequired, Completed, Failed, Ready (Ready added in S-00DS). | `Archived` missing. |
| Stage | `ProcessingStage` (Registered … ReprocessRequired, includes InReview/Approved/Rejected). | Stage mixes review and processing telemetry; must stay telemetry only. |
| Document type | `DocumentType` appears on many DTOs, but `MappingProfiles.ResolveDocumentType` derives it from the upload hint `SourceDocumentType` or the file extension (`PDFDocument`, `ImageDocument`, `GeneralDocument`). `DocumentContext.ClassificationResult` exists but is not the persisted source for DTOs. | Value is a placeholder, computed on every read. |
| Schema | `SchemaName` exists on one DTO (`Contracts.cs`) and `Schema` on the inbox DTO; both are computed from `SourceDocumentType`. | No persisted field, no resolver. |
| Extraction | `SyncfusionDocumentExtractionProvider` uses `DataExtractor.ExtractDataAsJson`; its output is provider-shaped. | No provider-independent extraction model. Classification must not depend on a vendor type-detection API (none exists in `Syncfusion.SmartDataExtractor.Net.Core` 34.1.33; D1 is superseded by the architecture below). |
| Classification ownership | Classification is application-owned. Schema resolution is application-owned. The extraction provider supplies raw extraction only. | Current flow classifies before extraction from hints/extensions; the target flow is `ExtractDataAsJson()` -> Normalized Extraction Result -> Classification Engine -> Classification Result -> `DocumentType`. |
| History | `HistoryEventTypes` catalogue, `DocumentContext.AuditTrail`, canonical history query. Includes `ClassificationCompleted`, `ProcessingStarted`, `ReviewRequired`, `ProcessingFailed`. | No schema-assignment event. |
| Review | `ReviewStatus`: NeedsReview, InReview, Approved, Rejected; assignment tracked separately (`ReviewAssigned` events). | Vocabulary differs from the requested Pending/Assigned/InReview/Approved/Rejected (D3). |
| Backfill | `ReviewBackfillService` + hosted service already exist (idempotent pattern). | No metadata backfill. |
| Persistence | In-memory repositories; EF Core not yet in the solution. | Schema spec is logical (§9). |

## 3. Functional Requirements

### FR-1 Lifecycle model
1. `Document.Status` is canonical. States: `Uploaded, Processing, Ready, ReviewRequired, Completed, Failed, Archived`.
2. Add `Archived = 6` to `DocumentStatus`. Existing numeric values MUST NOT change.
3. Allowed transitions (anything else is rejected and logged, never silently coerced):

| From | To |
|---|---|
| Uploaded | Processing, Failed |
| Processing | Ready, ReviewRequired, Failed |
| Ready | Completed, Failed |
| ReviewRequired | Completed, Processing (re-process), Failed |
| Completed | Archived |
| Failed | Processing (retry) |
| Archived | none (read-only) |

4. `Archived` documents are read-only: no review, edit, override or reprocess commands.
5. Transitions go through one Domain method on `DocumentContext` (extend the existing status setter path). No parallel status writers.

### FR-2 Review lifecycle separation
1. `Review.ReviewStatus` stays independent and is never written into `Document.Status`.
2. `ReviewRequired` + any review state may coexist.
3. Vocabulary (D3): `Pending` ≡ existing `NeedsReview`; `Assigned` is derived (assignee present) and is exposed as a read-model field, not a new enum member, to avoid a breaking change.

### FR-3 Processing-stage separation
1. `CurrentStage` is telemetry. Add no new use of it for filters, KPIs, dashboards or analytics.
2. Stage values for this phase: OCR, Classification, SchemaResolution, Extraction, Validation. Map onto existing `ProcessingStage` members; add `SchemaResolution` only if no existing member fits.
3. Existing stage-based reads outside lifecycle decisions (e.g. security checks) are out of scope and listed in the plan as follow-ups.

### FR-4 Document Classification
1. Executed only inside `BackgroundDocumentProcessor`, **after** OCR and the single extraction call, **once per processing run**, over the Normalized Extraction Result (FR-4B) by the Classification Engine (FR-4A).
2. Classification evaluates: extracted fields, extracted tables, extracted entities, document metadata and business signals.
3. Classification MUST NOT use: file extension, upload hints (`SourceDocumentType`), MIME type or document name. These stay on the record as input metadata only.
4. Never executed in Repository, Review Queue, Viewer, Search or Grid request paths (architecture test, §12).
5. Output: `ClassificationResult` (FR-4C). Types are normalised to the platform vocabulary (§3.1): `Invoice, Purchase Order, Bank Statement, Receipt, Tax Document, ID Card, Passport, Unknown`. Any unrecognised value maps to `Unknown`.
6. Classification failure does not fail the document when extraction succeeded: type = `Unknown`, confidence = 0, history records the failure reason. A hard extraction exception that prevents classification input → `Failed` with `ClassificationFailed`.
7. Admin override (`OverrideDocumentClassificationCommand`, existing) updates `DocumentType`, sets `ClassificationSource = ManualOverride`, and re-resolves schema metadata through the same Schema Resolution path, with a `ClassificationOverridden` history event. This is the only post-processing writer besides backfill.

### FR-4A Classification Engine
(R2) Default keyword/regex rules and thresholds come from the `ClassifierDefinition` of the System Package Library (FR-7C/7E); the engine holds no private copy.
1. A platform-owned contract in Application (`IClassificationEngine`, one method taking a Normalized Extraction Result and returning a Classification Result). It is **not** a vendor API and carries no provider types.
2. Responsibilities: evaluate the Normalized Extraction Result; evaluate classification rules; determine the winning document type; calculate classification confidence (0.0 to 1.0); generate the Classification Result.
3. Current implementation: a deterministic rule-based engine (field-name, table-header, entity and keyword signals). It replaces the extension-based `BuildClassificationResult`.
4. Extension point: a future AI Classification Engine implements the same contract and is selected by composition, without changing callers.
5. Pure with respect to I/O (no network or storage in the rule engine). Deterministic for identical input.

### FR-4B Normalized Extraction Model
1. A provider-independent contract in Domain (`NormalizedExtractionResult`) with the canonical structure: `Text`, `Fields`, `Tables`, `Entities`, `Metadata`.
2. Every extraction provider maps its raw output into this model inside its own adapter (the Syncfusion adapter maps `ExtractDataAsJson` output). Vendor types and raw JSON shapes do not cross the adapter boundary.
3. Purpose: provider independence, vendor decoupling, future extensibility.
4. Future consumers (contracts only now): Classification, Validation, Review, Routing, Analytics.
5. The model is an in-memory pipeline value for this phase; persisting it is out of scope (§11).

### FR-4C Classification Result Contract
1. The existing `ClassificationResult` on `DocumentContext` is extended (no parallel type) to carry: `DocumentType`, `ClassificationConfidence`, `MatchedSchema` (schema name the winning type resolves to), `ClassificationTimestamp` (UTC), plus `ClassificationSource` (`Engine`, `ManualOverride`, `Backfill`) and the existing candidate list.
2. Persisted and reusable by Repository, Review Queue, Viewer, History and Analytics.
3. Multi-match readiness: the winning result is persisted now. The existing candidate list is the seam for storing top-N matches (e.g. Invoice 88%, Tax Document 85%) later without a contract change; only the winner is guaranteed to be persisted in S005R.

### FR-5 Document Metadata Persistence
1. Persist on `DocumentContext`: `DocumentType` (string, max 128, non-null after processing) and `ClassificationConfidence` (decimal 0.0-1.0, non-null after processing). The upload hint `SourceDocumentType` is retained unchanged as input only.
2. Classification occurs once. Read models consume persisted metadata only; no read-time classification.
3. All DTO `DocumentType` values come from this field. `ResolveDocumentType` extension-based fallbacks are removed from read paths.

### FR-6 Schema Resolution
1. Runtime flow: Normalized Extraction Result -> Classification Engine -> `DocumentType` -> Schema Resolution -> Schema Metadata.
2. One centralized Schema Resolver (Application) maps `DocumentType` to Schema Metadata (FR-7A). Current implementation is a static mapping behind an interface (`ISchemaResolver`, see FR-6A); no `SchemaResolverV2`.

| Document Type | Schema Name |
|---|---|
| Invoice | Invoice Processing |
| Purchase Order | Purchase Orders |
| Bank Statement | Bank Statements |
| Receipt | Receipt Processing |
| Tax Document | Tax Processing |
| ID Card | Identity Documents |
| Passport | Passport Processing |
| Unknown / unmapped | Document Classifier |

3. Called exactly once in processing after classification, and again only by override and backfill. No I/O, case-insensitive on input, deterministic.
4. The mapping is the seam the future Schema Registry replaces. Schema configuration and administration remain client-owned and are not implemented here.

### FR-6A Schema Match Engine
(R2) The static implementation matches over the System Package Library; the mapping table below is a view of the library (FR-7C), and a test asserts they are identical.
1. A platform-owned contract (`ISchemaMatchEngine`) responsible for schema evaluation, rule evaluation, match scoring and classification support.
2. Current implementation: static mapping (document type to system schema; score 1.0 for a mapped type, fallback schema otherwise). Future implementation: Schema Registry runtime, without redesign.
3. The Schema Resolver consumes the Schema Match Engine; `ISchemaResolver` callers do not change when the registry arrives.
4. No registry storage, schema publishing, rule runtime or designer is introduced (§11).

### FR-7 Schema Metadata Persistence
Persist on `DocumentContext`: `SchemaName` (string, max 128) and `SchemaVersion` (string, max 32, default `1.0`). They are authoritative; DTOs read them, never recompute them.

### FR-7A Schema Metadata Contract
(R2) `SchemaMetadata` is the persisted projection of a `SchemaPackage` (FR-7B): same `SchemaName`, `SchemaVersion`, `SchemaSource`.
`SchemaMetadata` (Domain value object) contains `SchemaName`, `SchemaVersion`, `SchemaSource`. Example: `Invoice Processing`, `1.0`, `System`. `SchemaSource` values: `System` (current, all mappings), future `Imported`, `TenantDefined` (reserved names only; no runtime in S005R). `SchemaSource` is persisted with the metadata (default `System`).

### FR-7B Schema Package Foundation (contract only)
1. `SchemaPackage` (Domain, aggregate root) is the logical package used by Schema Administration. Fields: `PackageId`, `DocumentType`, `SchemaName`, `SchemaVersion`, `SchemaSource`, `PackageVersion`, `CreatedDate`, `UpdatedDate`, `Enabled`.
2. It aggregates: `SchemaDefinition`, `ClassifierDefinition`, `MappingDefinition` (0..n), `TestDefinition` (0..n), `SchemaDocumentation`.
3. These are **configuration assets**, not runtime engines. This phase delivers contracts, a pure factory, a pure validator and a static system library. No registry, persistence of packages, API or execution.
4. Alignment: `SchemaPackage.(DocumentType, SchemaName, SchemaVersion, SchemaSource)` equals the `ClassificationResult.MatchedSchema` / `SchemaMetadata` values (FR-4C, FR-7A). `DocumentContext` persists only `SchemaMetadata`; it never embeds a package.

### FR-7C System Schema Package Library
1. The platform provides built-in, immutable, code-defined system packages: Invoice Processing, Purchase Orders, Bank Statements, Receipt Processing, Tax Processing, Identity Documents, Passport Processing, Document Classifier (definitions in FR-7O).
2. Ownership: server generates, versions, validates, persists (future), executes (future); client configures.
3. **Single source of truth:** the library is the authoritative source for the Document Type -> Schema Name mapping (FR-6), default classifier keywords/threshold (FR-4A) and default fields. `ISchemaResolver` and the rule-based engine consume the library through a read-only seam (`ISchemaPackageSource`); no second copy of these values may exist in code.
4. Library packages carry `SchemaSource = System`, `SchemaVersion = 1.0`, `PackageVersion = 1.0.0`, `Enabled = true`.

### FR-7D Schema Definition Contract (`schema.json`)
Contains: `Fields[]` with `Name`, `DataType` (`string|number|decimal|integer|date|boolean|currency|table`), `Required`, `Hints[]`, `Pattern` (regex, optional), `AllowedValues[]` (optional), `DisplayOrder`. Field names unique within a schema (case-insensitive). The server is always the source of truth; the client renders and edits but does not define structure. No validation-rule execution (future Validation Rules Engine adds an optional `Rules` part additively).

### FR-7D.1 Tables, Groups and Multiple Items (ABBYY Vantage field model)
Each field also has `MultipleItems` (bool, default `false`) and `Children` (list of fields, default empty). Both are optional in `schema.json`, so packages saved before them load unchanged.
1. **Simple field** (every type except `table`, `object`): may set `MultipleItems` ("Allow multiple items", for example several PO numbers). Has no children.
2. **Table** (`table`): `Children` are its columns, at least one. A column is a simple field with every field property except `MultipleItems`; tables, groups and `array` cannot be columns. The table itself cannot set `MultipleItems`, because its rows repeat.
3. **Group** (`object`, shown as "Group"): `Children` are fields, tables or groups, at least one. May set `MultipleItems` (a repeating group).
4. Names are unique among siblings (case-insensitive), cannot contain `.`, and are referenced by dotted path (`LineItems.Quantity`). Display order is unique within each parent. Patterns and display-name length are checked at every level. At most 3 levels of nesting, counting the top level and table columns (ABBYY Vantage); a repeating group nested inside another group cannot hold tables, repeating groups or multiple-items fields.
5. These rules (`SchemaFieldStructure`) run on every package save and in `SchemaDefinitionChecks`. Import fills missing column types by inference, as for top-level fields.
6. System tables ship with columns (FR-7O): Invoice and Purchase Order `LineItems` = ItemCode, Description, Quantity, UnitPrice, Amount; Receipt `LineItems` = Description, Quantity, UnitPrice, Amount; Bank Statement `Transactions` = Date, Description, Amount, Balance.
7. `array` remains accepted for existing packages; new fields use `MultipleItems` on a simple type instead.

### FR-7D.2 Review Data Form Placement (ABBYY Vantage Manual Review)
The review workspace (`GET /reviews/{id}/workspace`) places the flat extracted fields on the schema of the review's enabled package, so the client can show tables as grids, groups as sections and multiple-items fields as value lists.
1. `Fields[]` gain `SchemaPath` (dotted leaf path, such as `LineItems.Amount`), `RowIndex` (1-based row of a table column, multiple-items field or repeating-group member) and `Required` (from the package schema, columns included). All are optional; older clients ignore them.
2. The response gains `Structure`: the schema as nodes `{ Path, Name, DisplayName, Kind (field | multiple | table | group), Required, MultipleItems, Children }`.
3. Placement (`ReviewFieldStructure`): names match ignoring case and punctuation; `Name (n)` is row n; the same name stored again without a number is the next row; a dotted name matches by path; a bare name goes to the top-level field of that name, else to the single column or group member of that name. A name matching several columns, or none, stays unplaced (null path). Rows of a table inside a repeating group are numbered across the document.
4. No package, no placement: the fields and response are as before. Validation issues are unchanged; the package is now read once per request for both.

### FR-7D.3 Review Scope: Schema Fields Only
Like ABBYY Vantage, Azure Content Understanding, AWS Bedrock Data Automation and Google Document AI, review covers the fields the schema defines.
1. With an enabled package for the review's schema, the review scope (`ReviewScope`) is the fields placed on the schema (FR-7D.2) whose original extracted value is non-empty, plus placed fields the schema marks required. Judging on the original value means clearing a value during review never hides it.
2. The workspace returns only in-scope fields, and its summary counts only them. Structure, validation issues and row numbering are computed over all extracted fields, so rows keep their numbers.
3. Approval (workspace verdict, draft verdict and the approve call) ignores a NeedsReview field outside the scope; required fields still block as before. `Review.Approve` and `Review.GetApprovalBlockers` take the scope as an optional argument; null keeps the earlier behaviour.
4. Fields outside the scope stay stored on the review (history, audit, approved data); nothing is deleted.
5. With no enabled package, every field is in scope, as before.

### FR-7D.4 Required Fields and Stored Counts from the Schema Package
1. Required fields come from the review's enabled schema package (looked up by schema name), as in ABBYY Vantage, where the skill's field definitions decide what is required. `ReviewScope` returns a `ReviewFieldScope`: `Visible` (FR-7D.3), `Required` (ids of placed fields the schema requires, every cell of a required table column included) and `MissingRequired` (required simple fields outside tables and repeating groups that have no extracted field). Matching is by placement and id, never by name, so an extracted "Invoice Number" satisfies the schema's "InvoiceNumber".
2. Approval (workspace verdict, draft verdict, approve call): a required field blocks while empty, Missing or NeedsReview; a missing required field blocks as Missing; a visible field blocks while NeedsReview. The name-based required list from `IExtractionSchemaService` still applies alongside.
3. Creation: with a package, an unresolved required field (table cells included) becomes Missing and a required field with no extracted field is added as an empty Missing field under its schema name, which the reviewer fills in; either sets the MissingRequiredField reason. Documents missing a required field therefore always go to review.
4. Tables are never listed as missing: rows cannot be added in review, so a required table is enforced through its required columns on the rows that exist.
5. Stored counts: `Review.Create`, `SaveDraft` and `Approve` take the scope, and the stored issue count and overall confidence (the queue's Issues and Confidence, and its issue-count sort) cover visible fields only. Existing reviews are corrected on their next save or approval; no migration.
6. A review whose schema package is not found keeps the earlier behaviour throughout.

### FR-7D.5 Structured Export Payload (ABBYY Vantage export model)
Every export carries the approved data shaped like the document's schema (`StructuredPayload`); there is no flat alternative.
1. A simple field is a value; a multiple-items field an array of values; a table an array of row objects (column name to value); a group an object; a repeating group an array of item objects. A table or multiple-items field inside a repeating group is nested in each item and holds only that item's rows, as in ABBYY.
2. Only schema fields are exported. Every schema field is present: a simple field without a value is `null` and a table or list without rows is `[]`.
3. Rows and items are placed by `ReviewFieldStructure` (FR-7D.2). An ABBYY-style indexed name places a value exactly: `LineItems[2].Amount` is row 2; `Accounts[2].Transactions[3].Date` is row 3 of item 2. A name without item numbers falls back to occurrence order, and a nested row without an item number goes to item 1.
4. JSON (REST, SFTP) sends the nesting as is; XML nests elements, with `Row` for table rows and `Value` for list values; CSV stays one record per document with indexed column names such as `LineItems[2].Amount`.
5. Mapping-based exports: a mapping entry's schema field names a top-level field or a dotted group path (`Payment.Iban`); a table, list or group is mapped whole. An empty value, empty list or `null` counts as no value.
6. A document with no schema package cannot be exported: its export job is created FailedPermanent with PayloadGenerationFailure.

### FR-7D.6 Rules and Mappings on Nested Fields (ABBYY Vantage)
1. A validation rule names any schema field by dotted path: a table column (`LineItems.Amount`), a group member (`Payment.Iban`) or a top-level field. `ValidationRuleDefinitionChecks` accept every path; a top-level rule still matches by name.
2. With the package schema, `ValidationRuleEngine` places the extracted fields (FR-7D.2) and runs a rule on a table column, multiple-items field or repeating-group member once per row; "required" on a column checks every existing row (an empty table has no rows to fail). Each violation carries `SchemaPath` and `RowIndex`, and the review workspace issues carry them too, so the review screen marks the exact cell. Without a schema, or for a rule whose field is not in it, rules match by extracted name as before.
3. New rule type `columnSum` (ABBYY column total): the rule's field is a table column, parameter `totalField` a single-value field outside tables and repeating groups, optional `tolerance` (default 0.01). A cell that is not a number is reported on its row; a total that differs, or is missing or not a number, is reported on the total field.
4. Export mappings name every top-level field (a table, list or group is mapped whole) and members of non-repeating groups by path (`MappingDefinitionChecks.MappableFields`); table columns and repeating-group members travel inside their table or group. The resolver does not warn about a group member when its group is mapped, or about a group when a member is.
5. `ClientValidationTranslator` accepts nested paths, keeps the confidence threshold per path, and round-trips a column total (`TotalField`).

### FR-7D.7 Best Value for Single-Value Fields (REQ-1)
A single-value field keeps exactly one value per document, or per row or item where it repeats (`BestValue`). Several values placed on the same field and row are ranked: a non-empty value; a value that parses as the field's type (date; number, decimal, integer and currency; boolean); the highest confidence; the earliest page, then extraction order. The losers are candidates: kept on the review, but outside the review scope (FR-7D.3), so they are not shown, counted, checked by rules, allowed to block approval or exported. The choice is made on the original extraction, so a reviewer's edit never changes it. Fields with Allow multiple items are unchanged.

### FR-7D.8 Schema-Aware Field Matching (REQ-3)
After classification and before the extraction is saved, `SchemaFieldMatcher` renames each extracted label to its schema path when it matches: first a field name, then, only if no field name matches, a comma-separated part of a field's description. Labels and names are compared ignoring case, spaces and punctuation, with built-in abbreviations (No, Num, Nbr and # → Number; Amt → Amount; Qty → Quantity; Dt → Date). The display name is not used. Grid-table cells carry a table id; a grid's headers are compared only with the columns of the schema table that fits most of them, and other labels only with fields outside tables. A label matching several fields equally stays as it was and is logged. The document's label is kept as `SourceLabel` (in the extraction JSON and the review's JSON; not a column of the extraction field table) and shown in review.

### FR-7D.9 Reviews Pinned to Their Package Version (REQ-2)
A review uses the package version it was created with (`ReviewPackages`), as ABBYY keeps every skill version a transaction still uses. `IPackageVersionStore` keeps immutable package snapshots and review pins in the generic entity table (kinds `schema-package-version` and `review-package-pin`), so no migration is needed. Review creation pins the review; the workspace, draft save, approval and export use the pinned version (schema, rules, review settings and the export mapping). A review with no pin is pinned to the current package the first time it is used. Saving a version keeps every pinned version plus the latest three of that package. The workspace returns the pinned `PackageVersion`, shown in the review header.

### FR-7D.10 Custom Packages Work Like Built-In Ones
Classification and schema resolution use every enabled, non-archived package in the package registry, built-in and custom alike (`ActiveSchemaPackageSource`), so a custom package's classifier, schema, field descriptions (FR-7D.8), review structure and export work exactly like a built-in package's.
1. The source keeps a snapshot of the registry's enabled packages, refreshed before each document is classified and before a manual classification override. A failed refresh keeps the previous snapshot and is logged; it never fails the document.
2. Until the first refresh, or without a registry, the built-in library is used, as before. The package registry still seeds itself from the built-in library.
3. When several enabled packages share a document type, a custom (non-system) package wins, then the most recently updated.
4. A disabled or archived package is not used, built-in ones included. The built-in Unknown (Document Classifier) package is always available as the fallback.

### FR-7E Classifier Definition Contract (`classifier.json`)
Contains: `Keywords[]` (term, optional weight), `RegexPatterns[]`, `ExamplePhrases[]`, `Threshold` (0.0-1.0), `ConfidenceRules[]` (named weighting/boost rules, contract only), `LlmEscalation` (`Enabled`, `Threshold`, `Provider` as opaque string; default disabled). Configuration contract only; classification execution remains server-owned (FR-4A).
Threshold rule (decision D7): a package `Threshold` is the minimum confidence for that package's document type to win; the global `Processing:Classification:MinConfidence` (D6, 0.5) is the floor below which the result is `Unknown`. Effective threshold = `max(package threshold, global floor)`. Keyword matching is case-insensitive whole-word/phrase; generic terms (e.g. `tax`, `tin`, `return`, `total`, `account`, `statement`) are weak signals and must not decide a type alone.

### FR-7F Mapping Definition Contract (`mappings/*.json`)
Contains: `Destination` (`SAP|Dynamics365|NetSuite|Oracle|Salesforce|Custom`), and `Entries[]` of `SchemaField`, `TargetField`, `Transform` (`none|dateISO|currency|lookup|uppercase|trim|custom`). `SchemaField` must exist in the package's `SchemaDefinition`. Execution of mappings is server-owned and a future spec; not built here.

### FR-7G Test Definition Contract (`tests/*`)
Contains: `SampleFile` (reference name only; binary assets are not embedded in the contract), `ExpectedClassification`, `ExpectedSchema`, `ExpectedFields`, `ExpectedJson`. Contract only; test execution is a future spec.

### FR-7H Schema Documentation Contract (`README.md`)
Sections: Business Description, Schema Description, Field Notes, Version Notes, ERP Notes, Migration Notes, Known Issues. Persisted and versioned by the server (future). Treated as inert text; the client must not render it as executable content.

### FR-7I Default Package Templates
Every package contains `schema.json`, `classifier.json`, `mappings/`, `tests/`, `README.md`. The server generates all of them; the client never generates the default structure.

### FR-7J Schema Package Factory
`ISchemaPackageFactory` (Application, pure, no I/O): `Create(documentType, schemaName)` -> `SchemaPackage` with metadata (new `PackageId`, `PackageVersion = 1.0.0`, `SchemaVersion = 1.0`, `SchemaSource` = `System` for library templates, timestamps from an injected clock), platform defaults and all five default artifacts (FR-7O). "New Schema" in the client is a future API over this factory. Output must pass FR-7L validation.

### FR-7K Schema Authoring Modes (contract support)
Visual authoring (primary), package import/export (secondary) and raw JSON editing of `schema.json`, `classifier.json`, `mapping.json` (advanced) are supported by the **contracts** only: every definition has a stable JSON representation (camelCase) that round-trips without loss. Rendering, editing and the import/export UX are client-owned.

### FR-7L Package Import Validation
A pure `ISchemaPackageValidator` returns a result with errors (no exceptions for invalid input) covering: required files present (`schema.json`, `classifier.json`, `README.md`; `mappings/` and `tests/` may be empty); structure (no unknown top-level entries, no path segments such as `..`, absolute paths or duplicate names); JSON well-formed; version validity (`SchemaVersion` `major.minor`, `PackageVersion` semver); schema integrity (unique field names, valid types, valid regex, `DisplayOrder` unique); classifier integrity (threshold 0.0-1.0, regex compiles with a match timeout); mapping/test references resolve to schema fields; document type integrity (in the platform vocabulary, FR-3.1, and equal across all files). Safety limits: max package size, file count, file size and JSON depth (configuration `Processing:SchemaPackage:Limits:*`); no code or scripts executed; `custom` transform and `lookup` are names only. **Invalid packages are rejected.** Imported packages are never `System` and cannot overwrite a system package.

### FR-7M Package Metadata Contract
`PackageMetadata`: `PackageId`, `PackageVersion`, `SchemaVersion`, `CreatedDate`, `ModifiedDate`, `Source` (`System|Imported|TenantDefined`), `Enabled`. Purpose: governance, versioning, promotion pipelines, auditing. Decision D8: `SchemaVersion` versions the field contract (persisted on documents); `PackageVersion` versions the whole package incl. classifier, mappings, tests, docs (not persisted on documents in S005R). `FR-7B` `CreatedDate/UpdatedDate` and `ModifiedDate` here are the same values (one field, `UpdatedDate` is the canonical name; `ModifiedDate` is its JSON alias).

### FR-7N Future API Foundations (contracts only)
Reserved, not implemented, no controllers or routes: schema packages, schema definitions, classifier definitions, mappings, tests, documentation. Reserved shape: `/api/schema-packages/{packageId}` with sub-resources `schema`, `classifier`, `mappings`, `tests`, `documentation`, and `export`/`import` actions. Any future endpoint must follow API-STANDARDS and the `ApiResponse` envelope and require Schema Administrator or Platform Administrator authorization and tenant scoping.

### FR-7O System Template Definitions
The factory/library generate these complete defaults. All thresholds below are the package default (D7). All keywords are weak/strong per FR-7E rules and are matched case-insensitively.

| Package (SchemaName) | DocumentType | Default fields (in display order) | Default keywords | Threshold |
|---|---|---|---|---|
| Invoice Processing | Invoice | InvoiceNumber, InvoiceDate, VendorName, VendorAddress, PurchaseOrderNumber, Currency, SubtotalAmount, TaxAmount, TotalAmount, PaymentTerms, DueDate | invoice, invoice number, amount due, bill to, payment terms, vendor | 0.70 |
| Purchase Orders | Purchase Order | PONumber, PODate, SupplierName, BuyerName, DeliveryDate, Currency, TotalAmount | purchase order, po number, supplier, buyer, delivery date | 0.70 |
| Bank Statements | Bank Statement | AccountNumber, AccountName, StatementPeriod, OpeningBalance, ClosingBalance, Transactions (table: Date, Description, Amount, Balance; FR-7D.1) | statement, account, opening balance, closing balance, transaction | 0.70 |
| Receipt Processing | Receipt | MerchantName, ReceiptDate, ReceiptNumber, TaxAmount, TotalAmount, PaymentMethod | receipt, merchant, payment method, total, tax | 0.70 |
| Tax Processing | Tax Document | TaxpayerName, TINNumber, TaxYear, TaxAmount, FilingDate | tax, tin, tax year, assessment, return | 0.70 |
| Identity Documents | ID Card | FullName, DateOfBirth, DocumentNumber, Nationality, IssueDate, ExpiryDate | identity, date of birth, nationality, card number | 0.70 |
| Passport Processing | Passport | PassportNumber, FullName, Nationality, DateOfBirth, IssueDate, ExpiryDate | passport, nationality, country code, passport number | 0.70 |
| Document Classifier | Unknown | DetectedType, ClassificationConfidence, ClassificationNotes | none (fallback package, never wins by keyword) | 0.50 |

Field data types and required flags (defaults): identifiers, names, addresses, terms = `string`; `*Date`, `StatementPeriod` start = `date`; `*Amount`, `*Balance` = `currency`; `Currency` = `string` (ISO 4217 pattern `^[A-Z]{3}$`); `TaxYear` = `integer`; `ClassificationConfidence` = `decimal`. Required defaults: Invoice `InvoiceNumber, InvoiceDate, VendorName, TotalAmount`; Purchase Order `PONumber, SupplierName, TotalAmount`; Bank Statement `AccountNumber, ClosingBalance`; Receipt `MerchantName, TotalAmount`; Tax `TaxpayerName, TaxYear`; ID Card `FullName, DocumentNumber`; Passport `PassportNumber, FullName`; Classifier `DetectedType`. LLM escalation: disabled in every package.

**Default mapping templates** (placeholders allowed) for SAP, Dynamics365, Oracle, NetSuite, Salesforce, each with entries `SchemaField -> TargetField (Transform)`. Example SAP/Invoice: `InvoiceNumber -> REF_DOC_NO`, `VendorName -> VENDOR`, `InvoiceDate -> DOC_DATE (dateISO)`, `TotalAmount -> AMOUNT (currency)`. Targets for other ERPs and document types are placeholders marked `"placeholder": true` until ERP owners supply them (D9).
**Default test assets:** per package, one placeholder `TestDefinition` with `ExpectedClassification` (the DocumentType), `ExpectedSchema` (SchemaName), `ExpectedFields` (the required field names) and `ExpectedJson` (empty-valued skeleton); `SampleFile` is a placeholder name.
**Default README** per package: Schema Name, Document Type, Version, Description, Supported Fields, Known Limitations, ERP Notes (plus the remaining FR-7H sections as empty headings).
**Governance:** system packages are platform-owned and immutable at runtime in S005R. Only Schema Administrators and Platform Administrators may modify system templates (enforced by the future package API; contract recorded now). Future sources: `System`, `Imported`, `TenantDefined`.

### 3.4 Package Event Compatibility (reserved, not implemented)
Names reserved for the future event publisher and history catalogue: `SchemaPackageCreated`, `SchemaPackageImported`, `SchemaPackageExported`, `ClassifierUpdated`, `DocumentationUpdated`. No constants, handlers or history entries are added in S005R.

### FR-8 Metadata-before-visibility
1. A document may enter `Ready`, `ReviewRequired` or `Completed` only if `DocumentType`, `ClassificationConfidence`, `SchemaName` and `SchemaVersion` are present. The transition method enforces this (throws a domain exception → processing marks `Failed` with `WorkflowFailed`).
2. Repository, Review Queue and Viewer queries exclude, or never expose, documents whose status is `Uploaded`/`Processing` with missing metadata only as `Processing` rows with `documentType = null`; documents in terminal-visible states always carry metadata.
3. Review creation (`EnsureReviewAsync`) reads `DocumentType`, `ClassificationConfidence`, `SchemaName` and `SchemaVersion` from the persisted document.

### FR-9 Lifecycle synchronization
Because every consumer derives from `Document.Status` at read time, synchronization is by construction. Required:
1. KPIs (`DocumentDashboardSummaryDto`), filters (`MatchesStatus`), grid badge (`BusinessStatus`), lifecycle view, dashboard, analytics and viewer use `Document.Status` only.
2. The existing reconciliation (status vs review decision, queue count vs `ReviewRequired` count) continues to run and logs mismatches.
3. Every status change appends a history entry (FR-10).

### FR-10 History integration (reuse existing framework)
| Moment | Event type | Category | Metadata |
|---|---|---|---|
| Classification done | `ClassificationCompleted` (reused; displayed as "Document Classified") | Workflow | `documentType`, `classificationConfidence`, `classificationSource` |
| Classification issue | `ClassificationFailed` (existing) | Error | reason |
| Schema resolved | `SchemaAssigned` (**new constant** in `HistoryEventTypes`) | Workflow | `schemaName`, `schemaVersion`, `documentType` |
| Processing begins | `ProcessingStarted` (existing) | Workflow | |
| Needs human review | `ReviewRequired` (existing) | Review | |
| Ready, Completed, Failed | existing `ProcessingCompleted` / `ProcessingFailed`; add `DocumentStatusChanged` only if no existing constant covers Ready/Completed/Archived | Workflow/Error | `from`, `to` |
| Override | `ClassificationOverridden` (existing) | UserAction | old/new type, old/new schema |
No new audit framework, table or endpoint. Events are appended with the original timestamp rules already used by history backfill.

### FR-11 Existing-data reconciliation (backfill)
1. Extend the existing hosted backfill pattern (`ReviewBackfillService` style) with a document-metadata pass; no new host.
2. Selection: documents where `DocumentType`, `ClassificationConfidence`, `SchemaName` or `SchemaVersion` is missing, status not `Uploaded`/`Processing`.
3. Rules: missing type → reuse the stored `ClassificationResult` / extraction `DocumentType` first (`ClassificationSource = Backfill`); otherwise run the Classification Engine over the **stored** extraction, mapped to the Normalized Extraction Result (the provider is never re-invoked); if neither exists → `Unknown`, confidence 0. Missing schema name/version → Schema Resolver. Persist all.
4. Idempotent: records with both values are never touched; re-running produces zero writes and zero history entries. Emits the same history events as FR-10 with metadata `source = backfill`.
5. Safe: per-document try/catch, failure leaves the record unchanged and logs; batch-limited; tenant-scoped through the default-tenant provider; no status change.

### FR-12 API exposure (existing contracts only)
Expose `documentType`, `classificationConfidence`, `schemaName` and `schemaVersion`:
| Surface | Contract |
|---|---|
| Repository list/detail/summary | existing inbox/detail DTOs (`Schema` kept as alias of `SchemaName` for backward compatibility) |
| Review queue and review workspace | existing review list/detail DTOs: add `schemaName` and `schemaVersion` (`documentType` already on `Review`) |
| Viewer | existing viewer DTO: add all four |
No new endpoints, no versioned DTOs. New properties are additive; JSON field names camelCase. Empty string is replaced by `null` when metadata is not yet assigned (non-terminal states only).

### 3.1 Supported Document Vocabulary (platform-owned)
`Invoice, Purchase Order, Bank Statement, Receipt, Tax Document, ID Card, Passport, Unknown`. The vocabulary is a platform contract. Changes go through the Schema Governance Process (specification change reviewed with the schema owners), never ad-hoc code edits. The vocabulary lives in one place (the normaliser) and is consumed by the Classification Engine and Schema Resolver.

### 3.2 Single Extraction Architecture
1. `ExtractDataAsJson()` is invoked **exactly once** per processing run; duplicate extraction calls are prohibited.
2. The resulting Normalized Extraction Result is reused for Classification, Schema Resolution, and (future) Validation, Review decisions, Routing and Analytics.
3. Pipeline order in `BackgroundDocumentProcessor`: Processing -> OCR -> Extraction (once, normalised) -> Classification -> Schema Resolution -> persist -> review record (always requested) -> ReviewRequired. **V1 update (task 1067820):** the pipeline no longer assigns `Ready`; every successfully processed document gets a Review record and moves to `ReviewRequired`. This replaces the former classification-before-extraction order.
4. Enforced by a call-count unit test and an architecture rule.

### 3.3 Extension Point Governance
Contracts and seams only; no future runtime is built in S005R.

| Current (S005R) | Future (separate spec) |
|---|---|
| Rule-based `IClassificationEngine` | AI Classification Engine |
| Static `ISchemaResolver` / `ISchemaMatchEngine` | Schema Registry Runtime |
| Package Library `ISchemaPackageSource` (static, code-defined) | Persisted, versioned Schema Registry packages |
| Classifier/Mapping/Test definition contracts (configuration only) | Mapping execution, test execution, LLM escalation runtimes |
| Validation contract (input: Normalized Extraction Result + Schema Metadata; no rules) | Validation Rules Engine |
| Review decision contract (existing review determination, fed by persisted metadata) | Review Policy Engine |
| Workflow metadata (document type, schema, confidence available for routing) | Workflow Routing Engine |

Rule: a future engine replaces an implementation behind its contract; it must not change the Normalized Extraction Result, Classification Result or Schema Metadata contracts incompatibly.

## 4. Dependencies
- Internal: `DocumentContext`/`DocumentStatus` (Domain), `BackgroundDocumentProcessor`, `ReviewRecordService`, `HistoryEventTypes`, repository query handlers, `DocumentMappingProfile`, backfill hosted service, default tenant.
- External: Syncfusion SmartDataExtractor for extraction only (`ExtractDataAsJson`). It is no longer a classification dependency. Licence handling is unchanged.
- Downstream: Enterprise Schema Foundation, Dynamic Review Forms, Validation Rules, Workflow Routing.

## 5. Runtime Requirements
- Extraction, classification and resolution run in the background processor only; per-document cost is one extraction call, one in-process rule evaluation and an O(1) lookup.
- Read paths do no extra work; they read persisted metadata fields.
- Backfill batch size and interval are configuration (`Processing:MetadataBackfill:*`), disabled-by-default switch allowed, logged summary counts.
- Structured log fields: `DocumentId`, `DocumentType`, `SchemaName`, `Status`, `CorrelationId`.
- Tenant isolation: every query and backfill pass is tenant-scoped.

## 6. API Contract Requirements
- Backward compatible; additive properties only; Swagger regenerated.
- Status strings in DTOs are the `DocumentStatus` names, now including `Ready` and `Archived`.
- Repository status filter accepts: Processing (Processing + Uploaded), Ready, ReviewRequired, Completed, Failed, Archived.
- `GET .../documents`, `.../documents/{id}`, review queue/detail and viewer responses use the `ApiResponse` envelope unchanged.

### 6.1 XML Documentation Requirements
Every public type, constructor, property and action added or changed by this spec (new DTO properties, the Normalized Extraction Result, Classification Engine, Schema Match Engine, Schema Metadata, the resolver, new enum member `Archived`, new `HistoryEventTypes.SchemaAssigned`) carries XML documentation: `<summary>` stating source of truth ("persisted at processing time; never recomputed"), `<param>`/`<returns>` for methods, and `<exception>` for the transition guard. Build treats missing XML docs on the public contract as a warning-as-error per API-GOVERNANCE-REFERENCE.

## 7. CQRS Design Guidance
- Commands: processing pipeline writes (internal, not an HTTP command); existing `OverrideDocumentClassificationCommand` extended to re-resolve schema metadata.
- Queries: existing handlers only; they MUST NOT call the Classification Engine, Schema Match Engine or Schema Resolver, or any extraction provider (none is injected into query handlers).
- Backfill is a command-side service invoked by the hosted service.
- Read and write models stay separate; DTO mapping reads persisted fields only.

## 8. Domain Event Guidance
- Domain facts: `DocumentClassified(documentId, tenantId, documentType, classificationConfidence, classificationSource, occurredAt)`, `DocumentSchemaAssigned(documentId, tenantId, schemaName, schemaVersion, documentType, occurredAt)`, `DocumentStatusChanged(documentId, tenantId, from, to, occurredAt)`.
- In this phase they are realised as **history entries** through the existing audit trail (no new bus, no outbox change). Naming and payload are fixed now so a future event publisher can emit the same facts without change.
- Events are emitted after the metadata is persisted, exactly once per transition, and carry the correlation id.

## 9. Data Model / Database Schema Specification (logical)
EF Core is not yet in the solution; the following is the contract for the in-memory model now and the migration later.

| Entity | Column | Type | Null | Notes |
|---|---|---|---|---|
| Document | `DocumentType` | nvarchar(128) | yes until processed | platform vocabulary (§3.1) |
| Document | `ClassificationConfidence` | decimal(5,4) | yes until processed | 0.0-1.0 of the winning type |
| Document | `ClassificationSource` | nvarchar(32) | yes until processed | Engine, ManualOverride, Backfill |
| Document | `ClassificationTimestamp` | datetime2 | yes until processed | UTC |
| Document | `SchemaName` | nvarchar(128) | yes until processed | resolver output |
| Document | `SchemaVersion` | nvarchar(32) | yes until processed | default `1.0` |
| Document | `SchemaSource` | nvarchar(32) | yes until processed | `System` now; `Imported`, `TenantDefined` reserved |
| Document | `Status` | int | no | add value 6 = Archived; no renumbering |
| Document | `CurrentStage` | int | no | telemetry only |
**Package model (logical, contract only; no table in S005R):** `SchemaPackage(PackageId, DocumentType, SchemaName, SchemaVersion, SchemaSource, PackageVersion, CreatedDate, UpdatedDate, Enabled)` 1..1 `SchemaDefinition`, 1..1 `ClassifierDefinition`, 0..n `MappingDefinition`, 0..n `TestDefinition`, 1..1 `SchemaDocumentation`. Future tables are additive; unique key `(TenantId, DocumentType, SchemaName, SchemaVersion)`; system packages are tenant-independent. Documents reference a package only through `SchemaMetadata`.

Metadata is reused by Repository, Review Queue, Viewer, History, Dashboard and Analytics. Top-N match results are not stored now; the candidate list in `ClassificationResult` is the seam (a child table `DocumentClassificationMatch(DocumentId, DocumentType, Confidence, Rank)` can be added additively later). Indexes: `(TenantId, Status)`, `(TenantId, DocumentType)`, `(TenantId, SchemaName)`. Migration (when EF Core arrives) is additive and reversible: add nullable columns, backfill (FR-11), then optionally enforce NOT NULL for non-processing statuses via check constraint `Status IN (0,1) OR (DocumentType IS NOT NULL AND ClassificationConfidence IS NOT NULL AND SchemaName IS NOT NULL AND SchemaVersion IS NOT NULL)`.

## 10. Backward Compatibility
Additive enum member, additive DTO properties, no endpoint/route change, `Schema` alias retained, numeric enum values stable, extension-based type placeholders replaced by real values (documented behaviour change for clients that matched `PDFDocument`).

## 11. Out of Scope
R2 additionally excludes (contracts, factory, validator and static library only): Schema Registry runtime, Validation Rules runtime, Workflow Routing runtime, Dynamic Forms runtime, Analytics runtime, AI Classification runtime, Package Marketplace, Git integration, Mapping execution runtime, Test execution runtime, Schema Designer runtime, package persistence and package APIs.
Introduced as contracts and extension points only (no runtime): Schema Registry, Validation Engine, Dynamic Forms, Workflow Routing Engine, Analytics Engine, Schema Publishing, Schema Designer. Also out: field/section/table definitions, validation and review rules, persisting the Normalized Extraction Result, persisting top-N matches, AI classification, client changes.

## 12. Testing Strategy
Test first from this spec. R2 adds unit tests: library contents per FR-7O (all 8 rows, thresholds, field lists, keywords); factory output completeness and validator pass; validator negative cases (each FR-7L rule); JSON round-trip; resolver and engine read the library (no duplicate mapping); architecture tests (package types have no vendor or Api references; factory/validator not referenced from query handlers; no controllers for packages).
| Level | Cases |
|---|---|
| Unit | Resolver mapping table (all 8 rows) incl. unknown/unmapped/case-insensitivity, version `1.0`, source `System`; Schema Match Engine static scoring; Normalized Extraction Result mapping from the Syncfusion adapter; Classification Engine rules (invoice, PO, bank statement, receipt, tax, ID, passport, garbage -> Unknown/0), determinism, ignores file name/extension/MIME/hint; transition table (allowed and rejected); metadata guard (FR-8); Archived read-only; type vocabulary normalisation |
| Unit | Processor: Invoice.pdf → Invoice/Invoice Processing persisted; PurchaseOrder.pdf → Purchase Order/Purchase Orders; extraction called once and its result reused by classification and resolution; classification called once; history order Classified → SchemaAssigned → ReviewRequired/Ready |
| Unit | ReviewRequired keeps metadata and status; review state change does not change Document.Status |
| Unit | Backfill: fills missing, skips complete, second run = zero writes, per-record failure isolation |
| Integration | Repository, review queue and viewer responses contain `documentType`/`schemaName`; filters and KPIs by `Document.Status` only (stage set to `InReview` must not change results) |
| Architecture | Query handlers and controllers do not reference the Classification Engine, Schema Match Engine, Schema Resolver or extraction providers; Domain contracts (Normalized Extraction Result, Schema Metadata) have no vendor type references;  no new `*V2` types; Domain has no Application reference |
| Contract | Swagger snapshot shows additive properties only |
Gate: unit + integration + architecture suites green; any failure → ask user (policy gate-failure-ask-user).

## 13. Acceptance Criteria
**Normalized Extraction**
1. A Normalized Extraction Result model (`Text, Fields, Tables, Entities, Metadata`) exists and is provider-independent; the Syncfusion adapter maps into it.

**Classification**
2. `DocumentType` is derived from extracted business data; not from file extension, upload hints, MIME type or document name (tests with misleading names/hints).
3. `ClassificationConfidence` is generated and the Classification Result (type, confidence, matched schema, timestamp, source) is persisted.
4. Classification runs once per processing run and never in a read request (architecture test).

**Schema Resolution**
5. Schema is resolved server-side from the 8-row table; Schema Metadata (`SchemaName`, `SchemaVersion` default `1.0`, `SchemaSource` `System`) is persisted.

**Single Extraction**
6. `ExtractDataAsJson()` executes once per run; its result is reused; no duplicate extraction (call-count test).

**Lifecycle, API, History, Backfill**
7. All seven statuses exist; the transition guard rejects invalid moves; Archived is read-only.
8. No document reaches Ready/ReviewRequired/Completed without type, confidence, schema name and schema version.
9. Repository, Review Queue and Viewer return persisted `documentType`, `classificationConfidence`, `schemaName`, `schemaVersion`; no placeholder derivation remains in read paths.
10. KPIs, filters, grid, dashboard and viewer agree and use `Document.Status` only; review status is never stored in `Document.Status`; stage is never used for filters.
11. History contains Document Classified (with confidence and source), Schema Assigned (with version) and lifecycle entries via the existing framework.
12. Backfill is idempotent, safe and repeatable and never re-invokes the provider.

**Schema Package Foundation (R2)**
15. `SchemaPackage`, `PackageMetadata` and the Schema, Classifier, Mapping, Test and Documentation definition contracts exist, are provider-independent and round-trip to JSON.
16. The System Package Library contains the 8 packages of FR-7O with the stated fields, keywords and thresholds; it is the only source for the type->schema mapping and default classifier rules.
17. `ISchemaPackageFactory` generates a complete package (5 artifacts) that passes `ISchemaPackageValidator`; the client never generates structure.
18. The validator rejects missing files, bad versions, duplicate fields, invalid regex, unresolved mapping/test references, unknown or inconsistent document types, path traversal and over-limit input; imported packages cannot be `System`.
19. No registry, API, persistence, mapping/test execution or marketplace code is added.

**Extensibility**
20. Contracts exist for a future Schema Registry, Validation Engine, Review Policy Engine and Workflow Routing (§3.3) without runtime implementations.
21. No V2 types/APIs/DTOs; existing tests pass; no breaking contract change.

## 14. Assumptions
- The platform vocabulary in §3.1 is sufficient for this phase.
- Single default tenant applies (`openspec/specs/default-tenant`).
- In-memory persistence remains until a persistence spec lands.

## 15. Open Decisions
| ID | Decision | Default if unanswered | Blocks |
|---|---|---|---|
| D1 | ~~`DetectDocumentType` source~~ **Superseded** by architecture refinement R1: classification is application-owned over the Normalized Extraction Result; no vendor detection API is needed. | Closed | none |
| D2 | S-005R was a forward reference in S-004R §17 ("Validation and QA"). Re-assign that scope to a later ID? | Yes, Validation/QA moves to the next free ID; update S-004R §17 in the planning task | Spec registration |
| D3 | Review vocabulary Pending/Assigned vs NeedsReview + assignee | Keep enum; derive Assigned | None |
| D4 | ~~Schema for ID Card and Passport~~ **Closed** by R1: Identity Documents / Passport Processing; Tax Document -> Tax Processing | Closed | None |
| D6 | Initial confidence scale and Unknown threshold for the rule-based engine (0.0-1.0; below the threshold -> Unknown). Reviewed with the schema owners. | Threshold 0.5, tunable via configuration `Processing:Classification:MinConfidence` | WP001B tuning only |
| D7 | Package threshold (0.70) vs global floor (0.5) | Effective = max(package, floor); package default used when package is enabled | WP001E, WP001B |
| D8 | `SchemaVersion` vs `PackageVersion` meaning | SchemaVersion = field contract, persisted on documents; PackageVersion = whole package, not persisted on documents | WP001C |
| D9 | ERP target field names for non-SAP mappings, non-invoice test samples, README wording | Placeholders flagged `placeholder: true` | None (content only) |
| D5 | Is `Ready → Completed` automatic or user-triggered? | Superseded in V1 (task 1067820): the pipeline never assigns `Ready`, so no document newly reaches it. `Ready` and `Ready -> Completed` stay in the enum and the transition table for existing data and compatibility only. Completion happens through review approval (`ReviewRequired -> Completed`). | Planning detail |

## 16. Traceability
- Source requirement: "Phase 1 Enterprise Document Classification & Lifecycle Foundation" (this task).
- Builds on: S-002R, S-004R, S-00DS lifecycle work (Ready status, status-only KPIs/filters), `openspec/specs/audit-history`, `openspec/specs/default-tenant`.
- Refinement: Architecture Refinement R1 (schema-driven classification), see `architecture-refinement-report.md` and `architecture-impact-assessment.md`.
- Governance refs: ARCHITECTURE-INDEX, MODULE-OWNERSHIP, SPECIFICATION-OWNERSHIP, IMPLEMENTATION-ROADMAP, SERVER-ARCHITECTURE-GUIDELINES, CQRS-STANDARDS, EVENT-DRIVEN-STANDARDS, EFCORE-STANDARDS, API-STANDARDS, API-GOVERNANCE-REFERENCE.

# Rule-based review (FR-7D.7)

- Review enforces the schema's rules: field rules (required, pattern, list, length, number range, date, column total), the designer's own `pattern` and `allowedValues` (as errors, unless an explicit rule of the same kind covers the field), and the schema `rules` expressions. Each rule has a severity, `error` or `warning`. An expression whose operand is missing counts the missing value as null.
- Approve (`POST /reviews/{id}/approve`) re-evaluates every rule on the values being approved. A failing `error` rule returns 422 with `code = ValidationRulesFailed` and `ruleIssues[]` (`fieldName`, `ruleId`, `code`, `severity`, `message`). Warnings never block.
- `ApproveReviewRequest.overrideReason` (optional, max 2000 characters) approves despite failing `error` rules. It needs the new permission `Review.Override` (TenantAdmin, ProcessingSupervisor); without it the response is 403. The override raises `ReviewApprovalOverridden`, audited with the reason and the rule id and field name pairs (no field values).
- `POST /reviews/{id}/validate` (`Review.Work`, operation `ValidateReview`) returns the validation view for the saved draft plus unsaved `modifiedFields`. It saves nothing and does not change the row version.
- Confidence: the field's own `confidenceThreshold` is the only confidence setting. A rule's `minimumConfidence` is still stored (old packages load unchanged) but no longer raises an issue. The defaults for a field with no threshold are unchanged.
- Date rules accept `mode` `past` (today or earlier) or `future` (today or later).
- The built-in invoice schema checks subtotal - discount + tax = total. The discount may be missing, positive or printed as a negative amount. A total from which a printed discount was not deducted is refused. An invoice whose subtotal is already printed after the discount is refused too; a person with `Review.Override` can approve it with a reason. A stored invoice schema keeps the rule it was saved with; "Reset to default" brings the new one.
- Expression rules compare amounts by their number: currency symbols (`$`, `€`), a three-letter code (`USD 12,600.00`) and spaces are ignored, and `12.600,00` is read as a decimal comma. `1,008` stays one thousand and eight.
- "Block export when validation fails" applies only to unresolved failures. When it is on and an error rule still fails on the approved values, the export job is created as `FailedPermanent` with reason `ValidationFailed`. An approval made through an override counts as acknowledging and accepting the failures, so the document exports normally, and the workspace reports `exportBlocked = false` for it. The override is raised before `ReviewCompleted`, so it is audited before the export step runs.
- Not evaluated: a schema expression rule that cannot be decided because a field it reads has no value (for example `TotalAmount > 100` with no TotalAmount) is returned in the validation view's `issues[]` with `evaluation = "notEvaluated"`. Its primary field is the first missing field. It is not a failure: it is not counted in `issueCount`, does not set `exportBlocked`, and never blocks approve. A rule that is decided without the value (for example `total != null`) still fails as before.
- Multi-field rules: every expression issue carries `relatedFields`, the other fields the expression reads, so the review screen shows the message on each involved field. Schema save already rejects a rule that names a field not in the schema.

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-1001 | 2026-12-01 | FR-7D.1: `FieldDefinition.MultipleItems` and `Children`; `SchemaFieldStructure` rules on save and in `SchemaDefinitionChecks`; nested display-name and import type inference; system tables get columns; Bank Statement `TransactionDate`/`TransactionAmount` removed in favour of `Transactions` columns; `UpdateSchemaFieldRequest` gains `MultipleItems`/`Children`; unit and integration tests updated | Domain build PASS. Schema unit suites (SchemaFieldStructure, SchemaDefinition, SystemSchemaPackageLibrary, SchemaFieldMetadata: 107 tests) PASS in an offline harness. Full solution build, `dotnet test` and integration tests NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1003 | 2026-12-01 | FR-7D.2: review workspace fields gain SchemaPath/RowIndex/Required and the response gains Structure (`ReviewFieldStructure`); FR-7D.1 nesting limited to 3 levels with ABBYY's nested repeating-group rule | `ReviewFieldStructureTests` and schema suites (114 tests) PASS in an offline harness. Full solution build, `dotnet test` and the workspace handler NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1004 | 2026-12-01 | FR-7D.3: review scope (schema fields that were extracted, plus required ones); workspace returns and counts only those; approval ignores NeedsReview fields outside the scope in workspace, draft and approve | `ReviewScopeTests`, `ReviewAggregateTests` and schema suites (186 tests) PASS in an offline harness. Full solution build, `dotnet test` and the three handlers NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1005 | 2026-12-01 | FR-7D.4: `ReviewFieldScope` (visible, required by id, missing required) from the schema package; enforced at creation, draft verdict, workspace verdict and approval; stored issue count and confidence scoped; placeholder health text updated | `ReviewScopeTests` (12), `ReviewAggregateTests` and schema suites (192 tests) PASS in an offline harness, with a mutation check on the required rule. Full solution build, `dotnet test` and the create, draft, approve and workspace handlers NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1006 | 2026-12-01 | FR-7D.5: structured export payload (`StructuredPayload`) for mapping-based and saved-destination exports; ABBYY-style indexed names in `ReviewFieldStructure` (item and row); nested XML and indexed-path CSV; `PayloadBuilder` maps tables, lists, groups and dotted paths; flat payload removed | `StructuredPayloadTests`, `DestinationDeliveryTests` (23) and schema/review suites (192) PASS in an offline harness, with a mutation check on per-item nesting. `ExportFoundationTests`, `ExportRuntimeTests`, `SftpDestinationDispatcherTests`, full build and `dotnet test` NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1007 | 2026-12-01 | FR-7D.6: rules on nested fields by path, per-row column rules with SchemaPath/RowIndex on violations and review issues, `columnSum` rule, path-aware rule checks and mappings, client-translator paths and column totals | `NestedValidationTests` plus the existing rule engine, rule check, mapping check and translator suites (265 tests with the schema suites) PASS in an offline harness, with a mutation check on per-row rules. Full build and `dotnet test` NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1008 | 2026-12-02 | FR-7D.7 best value for single-value fields; FR-7D.8 schema-aware field matching with source labels; FR-7D.9 reviews pinned to their package version (version store on the entity table, pinned version in workspace, draft, approval and export) | `BestValueTests`, `SchemaFieldMatcherTests`, `ReviewPackagePinningTests` and the existing schema, review, rule and export suites (283 tests) PASS in an offline harness, with mutation checks on candidate scope, name-before-description matching and pinning. Full build, `dotnet test`, the database version store and the handlers NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1009 | 2026-12-02 | FR-7D.10: classification and schema resolution use every enabled registry package (custom and built-in), refreshed per document; custom package wins a shared document type | `ActiveSchemaPackageSourceTests` and all earlier harness suites (287 tests) PASS offline, with a mutation check on the custom-first rule. Full build, `dotnet test` and the pipeline NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-RULES | 2026-12-03 | FR-7D.7: rules enforced in review and at approve (422 `ValidationRulesFailed`); `Review.Override` permission (TenantAdmin, ProcessingSupervisor) and audited `ReviewApprovalOverridden`; `POST /reviews/{id}/validate`; rule `minimumConfidence` no longer evaluated (field threshold decides, defaults unchanged); designer pattern/allowedValues and date past/future enforced; schema expression rules evaluated with severity | Solution build PASS. Unit 2123/2124, integration: new `RuleBasedApprovalApiTests` 4/4; the remaining failures (ClassificationEngine DI, workspace contract shape, 4 `ValidationReviewRoutingTests`) also fail on the base commit 93154da. Architecture 24/24 |
| IDP-RULES | 2026-12-03 | FR-7D.7 export: "Block export when validation fails" blocks only unresolved failures (`ValidationFailed`); overridden approvals export; workspace `exportBlocked` agrees | Export integration tests (blocked without override, allowed with override) PASS; full suites in the PR |
| IDP-RULES | 2026-12-03 | FR-7D.7 fix: expression rules read amounts with currency marks, so `subtotalAmount + taxAmount != totalAmount` fires on extracted values such as `$12,600.00` | `Invoice_rules_give_one_error_and_one_warning` (4 value formats) PASS; full suites in the PR |
| IDP-RULEVAL | 2026-12-04 | FR-7D.7: `evaluation = notEvaluated` issues and `relatedFields` on workspace and validate issues (additive); `SchemaRuleEvaluator.NotEvaluated`, `ValidationRuleEngine.NotEvaluated`; not-evaluated issues excluded from `issueCount`, `exportBlocked` and approval | Solution build PASS. `SchemaRulesTests` 15/15 (3 new), review and rule unit filter 650 with the new tests PASS, `RuleBasedApprovalApiTests` 5/5. Full unit and integration suites NOT RUN |
| 0001 | 2026-12-23 | FR-7D.7 fix: the total rule of the built-in invoice schema counts the discount, so a correct invoice with a discount can be approved | `InvoiceTotalRuleTests` |
