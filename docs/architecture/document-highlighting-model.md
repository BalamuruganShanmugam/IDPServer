# Document Highlighting Model

## 1. Purpose

Define the highlight projection used by the document viewer workspace.

## 2. Source Data

Highlights are derived from extraction data when available.

The model reuses existing extracted field metadata instead of inventing a separate annotation store.

## 3. Highlight Classes

- HighConfidence: 90 and above
- MediumConfidence: 75 to 89
- LowConfidence: below 75

## 4. Required Properties

Each highlight should expose:

- FieldName
- FieldValue
- PageNumber
- Confidence
- HighlightClass
- BoundingBoxReference
- Source

## 5. Behavior

- missing extraction data should yield an empty highlight set
- confidence values must remain numeric and bounded
- highlight metadata should remain stable across viewer requests

## 6. Traceability

This model supports:

- [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md)
- [WP-009 Extraction Viewer](../work-packages/WP-009-extraction-viewer.md)
