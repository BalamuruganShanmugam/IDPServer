# Document Extraction Model

## 1. Purpose

Define the canonical extraction response model used by WP-009 and the future review workflow in WP-010.

## 2. Model Summary

The extraction viewer must return a single document envelope that combines:

- document identity
- lifecycle state
- extraction metadata
- confidence summary
- extracted fields

## 3. Canonical Response Shape

The server contract should expose a flat DTO with these logical groups:

### 3.1 Document Summary

- DocumentId
- DocumentName
- DocumentType
- DocumentStatus
- CurrentStage
- Progress

### 3.2 Extraction Summary

- OverallConfidence
- ExtractedAt
- ExtractionEngine
- ExtractionVersion

### 3.3 Field Summary

- TotalFields
- HighConfidenceFields
- MediumConfidenceFields
- LowConfidenceFields
- Fields

## 4. Lifecycle Integration

Extraction must reuse the canonical lifecycle model:

- DocumentStatus remains business-facing
- CurrentStage remains technical
- Progress is derived from CurrentStage

Expected extraction stages:

- ExtractionProcessing
- ExtractionCompleted

Review handoff uses:

- ValidationRequired

## 5. Audit and Traceability

Every extraction read must be traceable by:

- DocumentId
- UserId
- Timestamp
- CorrelationId

The document envelope is read-only in WP-009 and prepares the document for review actions in WP-010.
