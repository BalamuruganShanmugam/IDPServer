# Extraction Field Contracts

## 1. Purpose

Define the field-level contract used by the extraction viewer grid and details panel.

## 2. Field DTO

Each extracted field must provide:

- FieldName
- FieldValue
- Confidence
- PageNumber
- Source
- ValidationStatus
- BoundingBoxReference
- Metadata

## 3. Field Semantics

### 3.1 Confidence

Confidence must be expressed as a percentage value from 0 to 100.

### 3.2 Validation Status

ValidationStatus is a field-level readiness indicator for review workflows. It must not replace the document lifecycle state.

Suggested values:

- Validated
- PendingReview
- NeedsReview

### 3.3 Bounding Box Reference

BoundingBoxReference is a stable identifier that can later resolve to a real text region, region set, or OCR coordinate payload.

## 4. Metadata

Metadata should support future enrichment without breaking the field schema.

Recommended keys:

- provider
- page
- source
- region
- extractionMode

## 5. Sorting and Determinism

The field collection should remain deterministic.

Recommended ordering:

1. highest confidence first
2. lowest confidence last
3. stable secondary ordering by page number and field name
