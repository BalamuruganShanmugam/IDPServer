# Schema Selection Specification

Spec format: leaf-v3
Specification ID: ST-SCHSEL
Domain: schema-selection
Repository: server
Work item: 0001
Status: APPROVED
Version: 1.0

## Purpose

How the rule-based classifier chooses the schema of a document, what happens when two schemas fit almost equally well, and when a
document may skip review.

## Background

Before 0001 every matched keyword added 0.5 without a limit, so a schema with many common keywords beat a better match, and equal
scores were decided by "user schema first, then latest updated". A wrongly chosen schema could be approved without review.

## Requirements

1. Score of a schema = 0.5 x share of its fields found + 0.5 x weight of its strongest matched keyword. Fields are the schema's own
   fields and the ticked classification fields. A keyword without a weight counts as 0.8. Weights are limited to 0..1. The number of
   matched keywords does not matter. The score is stored and reported as the classification confidence.
2. The highest score wins. There is no priority for built-in or user schemas, and the date of the last change is not used. Equal scores
   are ordered by schema name so that the result is stable.
3. A document is recognised by a schema as before 0001: share of fields found + 0.5 per matched keyword must reach the effective
   threshold (the higher of the schema's threshold and `Classification:MinConfidence`). A document no schema recognises is Unknown.
4. Close result: the lead of the best schema over the next is less than 0.10.
   - One is built in and the other is a user schema: the user schema is used and the document goes to review.
   - Both are user schemas, or both are built in: the best one is proposed, the document goes to review and a person picks the schema.
5. Review may be skipped only when all of these hold: the score reaches the schema's effective threshold, the result is not close,
   the required fields pass (S-012 auto approval), and AI did not fail or report doubt. A lower score keeps the schema but goes to review.
   - Rules: no rule of Error severity fails, neither a validation rule nor a rule of the schema itself, and a required table has rows.
     Warnings and disabled rules do not matter.
   - The schema does not have "Require manual review" switched on. The setting starts **on** for a new, imported (whatever the file says),
     duplicated or reset schema and for the built-in schemas of a new installation. A stored schema keeps its setting; one that never saved
     it counts as off.
   - Empty table column: when a table has rows and a column that should have values is empty in every row, the document goes to review.
     "Should have values" means a required column, or an optional column whose heading is in the document. An optional column the
     document does not have does not matter.
   - Joined headings: when the document reader returns the headings of neighbouring columns as one cell ("Amount Balance") while the
     values below are separate, the heading is split and each column keeps its values. When the words do not divide clearly, nothing is
     guessed; the columns stay empty and the document goes to review.
6. The candidates (schema name, type, built in or not, score) and the reason for the review are stored with the classification.
7. A review caused by rule 4 or 5 has the reason `ClassificationUncertain`.
8. AI that confirms the type keeps the schema and any close result chosen by the rules. AI that picks another type which has more than
   one enabled schema uses the user schema and the document goes to review.
9. Person picks (rule 4, same kind). The review page shows the close schemas with their scores. The review cannot be approved until a
   person picks one; the server refuses an approval with 422 and rejecting stays possible. Only an enabled candidate can be picked.
   - The schema already used: the review stays open with its values and can be approved.
   - Another schema: the review is closed as replaced (not rejected), the saved text is matched to the picked schema without running OCR
     again, and a fresh review opens. Edits of the closed review stay in its history and are not carried over.
10. A picked schema is never auto approved, and matching the document again keeps the pick, also when the saved text cannot be reused.
    Classifying the document again on request (manual reprocess) starts over and may ask again.
11. Picking needs the same permission and lock as approving (`Review.Work`). Rule 4, mixed kind: the same choice is offered but it does
    not block the approval. Who picked, the old and the new schema are in the document history.

## Assumptions

- A type chosen without scores (a type set by hand, or found by the built-in type detector) still resolves to the user schema first,
  because there is no score to compare.

12. A person sets the type (`POST /api/v1/documents/{id}/classification/override`). A reason is required (400 with a message without one).
    The document must be in review (409 otherwise) and the type needs an active schema (400 otherwise); a refusal changes nothing. The open
    review is closed as replaced, the saved text is matched to the schema of the new type and a fresh review opens. Such a document is
    never approved automatically. The reason, the old and the new type and schema are kept in the history.

## Open Decisions

None.

## Acceptance Criteria

- Sample_Invoice_Schema_Matching.pdf with both invoice schemas on: 0.869 (built in) and 0.864 (user) give the user schema and a review.
- One strong keyword and five strong keywords give the same score.
- A lead of exactly 0.10 is not close.
- invoice_without_key_value.pdf (0.40 and 0.40) is not Unknown: the user schema is used and the document goes to review.
- Two close user schemas: Approve answers 422 until one is picked with `POST /api/v1/reviews/{reviewId}/schema`.
- Picking the other schema gives a new review on that schema with the same saved text.

## Traceability

0001; `src/BoldIdp.Application/Processing/ClassificationEngine.cs`, `BackgroundDocumentProcessor.cs`,
`Reviews/Decisions/ChooseReviewSchema.cs`; `tests/BoldIdp.UnitTests/SchemaChoiceTests.cs`, `ClassificationEngineTests.cs`,
`Reviews/Drafts/SchemaPickTests.cs`, `SchemaRematchTests.cs`.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-12-22 | 0001 | (pending) | feature | New scoring, close results, and the conditions for skipping review | All |
| 2026-12-22 | 0001 | (pending) | feature | A person picks between close schemas before approval | Requirements 9-11, acceptance |
| 2026-12-23 | 0001 | 0001 | bugfix | Amounts under joined table headings were lost and the document was still approved automatically. Joined headings are split, and a table column that should have values but is empty in every row sends the document to review | Requirement 5 |
| 2026-12-23 | 0001 | 0001 | bugfix | A document that breaks an Error rule, or whose schema requires a manual review, was approved automatically. Both now go to review | Requirement 5 |
| 2026-12-23 | 0001 | 0001 | bugfix | Changing the type without a reason answered 500; with a reason the document stayed in Processing for ever and its review was lost | Requirement 12 |
| 2026-12-23 | 0001 | 0001 | change | New, imported, duplicated and reset schemas start with "Require manual review" on. Stored schemas do not change | Requirement 5 |
| 2026-12-30 | T-901 | not assigned | change | The "Require manual review" setting is removed: a document that meets the conditions is approved automatically with every schema, also after an upgrade | Requirement 5 |
| 2026-12-31 | T-901 | not assigned | change | The "Require manual review" setting is back, on for new, imported, duplicated, reset and built-in schemas | Requirement 5 |
