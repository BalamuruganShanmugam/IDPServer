# Highlighting Data Model

## 1. Purpose

Define the persisted highlight support model for the review workspace and document viewer.

## 2. Highlight Support

Highlight support is derived from persisted field metadata.

## 3. Coordinate Mapping

- Map persisted location metadata to viewer highlights.
- Do not fabricate coordinates when metadata is missing.
- If metadata is unavailable, highlight support must be reported as unavailable.

## 4. Viewer Integration

- WP-009 can render persisted highlights.
- WP-010 can use highlights for validation workflows.
- WP-011 can use highlights for document viewing and navigation.
