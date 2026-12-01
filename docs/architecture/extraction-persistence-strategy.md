# Extraction Persistence Strategy

## 1. Purpose

Define how extraction data must be persisted and versioned.

## 2. Storage Rules

- Persist authoritative values only.
- Do not recalculate confidence during reads.
- Do not transform native geometry payloads.
- Store field and document confidence separately.

## 3. Versioning Strategy

- Persist extraction engine name.
- Persist extraction engine version.
- Preserve the extraction timestamp for each session.

## 4. Metadata Preservation

- Store raw metadata payloads.
- Preserve bounding boxes, polygons, regions, and OCR positional data exactly as returned.
- Keep metadata attached to the originating field.
