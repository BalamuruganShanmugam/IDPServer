# Processing Pipeline

Spec format: leaf-v3
Specification ID: SV-PIPELINE
Domain: documents
Repository: server
Status: AS-BUILT (product approval of the leaf is pending)

From a queued job to a review or an automatic approval. AI steps are SV-AI, review rules SV-REVIEW. The design document `openspec/S005R-document-classification-lifecycle-foundation/spec.md` explains the intent; this leaf describes the code.

Entry point: `src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs`.

## 1. Steps

| Step | Progress | Code | Failure |
|---|---|---|---|
| Read the file, check for damage | 0 | `DocumentFileInspector` | Failed, reason `InvalidOrCorruptedDocument` or `NoExtractableContent`; final, only a new upload helps |
| OCR | 25 | `SyncfusionOcrProvider` | "unavailable" is recorded as OcrFailed and processing continues |
| Extraction, once | 50 | `SyncfusionDocumentExtractionProvider` in `Infrastructure.cs` | an exception fails the document; a fallback or empty result is recorded and goes to review |
| Classification | 75 | `ClassificationEngine.cs`, `SmartTypeFallbackClassifier`, AI | an exception gives type Unknown |
| Schema | 75 | `DocumentSchemaResolver` | falls back to "Document Classifier" |
| Match labels to schema fields | | `SchemaFieldMatcher` | ambiguous labels stay unmatched |
| AI extraction | | SV-AI | rules result kept, review forced |
| Save the extraction | | `ExtractionPersistence.cs` | Failed |
| Auto approval, or a review | 100 | `AutoApprovalEvaluator`, `ReviewRecordService` | Failed; a ReviewRequired document never exists without a review |

One bad job never stops a worker. The upload's correlation id is kept to the end.

## 2. Job kinds

| Job stage | Queue | Work |
|---|---|---|
| Queued | upload | everything |
| Reclassify | upload | saved extraction, new classification |
| SchemaRematch | re-match | saved extraction, same type and schema, new matching and review |

If the saved extraction cannot be reused, both fall back to the full run; re-match fallbacks run one at a time.

## 3. Extraction readers

`SyncfusionLayoutFieldExtractor` turns the extractor's JSON into fields. The helpers in `src/BoldIdp.Application/Extraction/` each fix one layout problem, are pure, and explain it in their class comment:

| Helper | Problem |
|---|---|
| `LayoutTableReader`, `TextTableReader` | tables as cells, or as plain lines |
| `LabelColumnReader`, `StackedLabelReader`, `InlinePairSplitter`, `AmountLineReader` | label columns, labels above values, several pairs in one line, amounts without a colon |
| `OcrLineFields` | text the extractor skipped, or cut labels; added fields get 0.5 confidence |
| `OcrLineLocator` | narrows a highlight to the words of the value |
| `ScannedPdfPages`, `OcrGridPages` (Infrastructure) | pages that are pictures; a page returned as one large table (lines get 0.7) |

OCR results from the engine have no confidence; 0 means "not reported". Scanned PDFs above 50 pages are not read by OCR.

Before changing a helper, run its tests: the readers share input and order matters.

## 4. Classification

Every enabled package is scored against the extraction only, never the file name or upload hint.

- Field score = found fields / all fields of the schema. `Score` counts every schema field, not only the ticked classification fields, although the class comment says ticked fields share the score. Unticking a field in the designer has no effect (SG-08).
- Each matched keyword adds 0.5 (whole words, ignoring case and punctuation).
- Not used: keyword weights, field weights, regex patterns, example phrases, confidence rules.
- Order: at least half of the fields found, then score, custom before built-in, latest update, name.
- The best package at or above its threshold wins: the larger of the package threshold and `Processing:Classification:MinConfidence` (0.5). Reported confidence is capped at 1.0.
- No winner: the Syncfusion detector may name one of seven built-in types (confidence 0.5), then AI, else Unknown.
- `autoAssignSchema: false` keeps the type and assigns the fallback schema.

Packages come from `ActiveSchemaPackageSource`, refreshed before each document.

## 5. Matching to the schema

Field name first, then the aliases (`hints`). Case, spaces and punctuation are ignored and common abbreviations expanded ("Inv No" is InvoiceNumber). Table headers also accept one clear near miss (0.8). The display name is not used. Matched fields take the schema path as name and keep the document's label in `SourceLabel`.

## 6. Auto approval (S-012 in the client)

Completed without a review when all of these hold:
- the document has a schema package;
- every required field outside tables has a value at or above its threshold (the field's `confidenceThreshold`, else 85);
- with no required field: at least one field was found and all found fields meet their threshold;
- AI did not fail, did not ask for a review and filled in no value;
- no rule of Error severity fails, and no table column that should have values is empty in every row;
- the schema choice does not need a person (SV schema-selection, requirement 5);
- the schema does not have "require manual review" on.

The status goes through Ready to Completed, history gets AutoApproved, and exports are created.

## Acceptance Criteria

- AC-1 The extractor runs at most once per full job.
- AC-2 A failed document always has a history entry with the reason.
- AC-3 The same extraction and packages always give the same classification.

Tests in `tests/BoldIdp.UnitTests/`: `BackgroundDocumentProcessorTests`, `ClassificationEngineTests`, `AutoApprovalEvaluatorTests`, the extraction tests; `ProcessingPipelineIntegrationTests` in `tests/BoldIdp.IntegrationTests/`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-23 | SPEC-REVIEW | not assigned | docs | First version, written from the source at commit 6f0fd84. No code change. Tests NOT RUN | All |
| 2026-12-30 | T-901 | not assigned | change | The "require manual review" setting is removed. The conditions are corrected to what the code does (default threshold 85, error rules, empty columns, AI values) | 6 |
| 2026-12-31 | T-901 | not assigned | change | The "require manual review" setting is back: a schema that has it on is never approved automatically | 6 |
