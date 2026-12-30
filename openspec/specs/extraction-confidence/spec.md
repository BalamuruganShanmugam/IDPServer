# Extraction Confidence Specification

Spec format: leaf-v3
Specification ID: ST-EXTCONF
Domain: extraction-confidence
Repository: server
Status: DRAFT
Work item: TASK-0017

## Purpose

Define how the confidence of a field matched to a schema is calculated in `SchemaFieldMatcher`.

## Background

Confidence is the engine score times the label match quality (1.00, 0.95, 0.90, 0.85, 0.80). It used to be multiplied by 0.7 when the value did not read as the schema data type. That penalty is removed.

## Requirements

- R1: A value that does not read as the schema data type SHALL NOT lower the confidence.
- R3: In `SchemaFieldMatcher.Apply` the engine score SHALL be the rules' score 1.0 (`RulesEngineScore`), so a field from an OCR'd image scores like one from a regular PDF, whatever the OCR per-word confidence; a field read only from OCR text (score `OcrLineFields.OcrConfidence`, 0.5) keeps that score.
- R2: Confidence SHALL be the engine score (0.5 when it is 0 or less) times the match quality, rounded to two decimals and clamped to 0..1, independent of data type and value.

- R4: A field of type Number, Decimal or Integer, single or table column, SHALL hold a number or nothing. Save Draft refuses the values it saves and Approve refuses all values of the review with 422 and a message that names the field, the row and the text ("Unit Price in row 2 must be a number. ..."). An override of rules does not lift this. The form shows the same message on the cell while typing. Auto approval sends such a document to review.
  - A field of type Date follows the same rule with "must be a date" and the code `NotADate` (a number: `NotANumber`). Accepted: day or month first, two- or four-digit years, English month names, an optional time. A time alone or words around the date make it text.
  - Accepted numbers: a sign or brackets, a currency sign or code, thousands separators, a decimal point or comma, a percent sign. Other words before or after the number make it text.

### API Documentation Requirements

No public API surface is added. `SchemaFieldMatcher.Score` is simplified to take the engine score and the match quality.

## Assumptions

- Stored confidences of documents already processed are not rewritten.

## Open Decisions

None.

## Acceptance Criteria

- A Decimal field with value "abc", engine 0.9 and exact label match has confidence 0.9.
- Date, Integer and Boolean mismatches give engine score times match quality.

## Traceability

TASK-0017; `src/BoldIdp.Application/Extraction/SchemaFieldMatcher.cs`; `tests/BoldIdp.UnitTests/SchemaFieldMatcherTests.cs`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2025-01-01 | TASK-0017 | TASK-0017 | feature | Removed the 0.7 type mismatch penalty from extraction confidence | Requirements, Acceptance Criteria |
| 2025-01-02 | TASK-0017 | TASK-0017 | feature | Matched fields use the rules' 0.9 engine score instead of the OCR word confidence | Requirements |
| 2026-12-23 | 0001 | 0001 | bugfix | A number field accepted any text when saving and approving | R4 |
| 2026-12-30 | TBD | not assigned | bugfix | A date field accepted any text when saving and approving | R4 |
