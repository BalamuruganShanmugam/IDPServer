# Extraction Response Contract

## 1. Purpose

Define the canonical extraction response contract used by the API, viewer, and downstream review workflows.

## 2. Contract Goals

- stable response shape
- business-field visibility
- confidence visibility
- page/source traceability
- future review-workspace compatibility

## 3. Canonical DTO

The current public contract is shaped around `DocumentExtractionDto` and `ExtractedFieldDto`.

### 3.1 Document-Level Properties

- DocumentId
- DocumentName
- DocumentType
- DocumentStatus
- CurrentStage
- Progress
- OverallConfidence
- ExtractedAt
- ExtractionEngine
- ExtractionVersion
- TotalFields
- HighConfidenceFields
- MediumConfidenceFields
- LowConfidenceFields
- Fields

### 3.2 Field-Level Properties

- FieldName
- FieldValue
- Confidence
- PageNumber
- Source
- ValidationStatus
- BoundingBoxReference
- Metadata

## 4. Contract Rules

- Confidence values are exposed as numeric values in the public contract.
- Page number and source are required for traceability.
- BoundingBoxReference exists as a logical contract value, but it is not yet proven to represent native geometry.
- The API must not leak raw implementation assumptions into the viewer.

## 5. Traceability Rules

The response contract must support audit and review use cases by preserving:

- document identity
- extraction source
- page association
- confidence
