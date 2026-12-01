# Extraction Review Dependencies

## 1. Purpose

Describe the dependency chain between extraction persistence and review-facing features.

## 2. Dependency Chain

- WP-009 Extraction Viewer consumes persisted extraction data.
- WP-010 Review & Validation consumes persisted extraction data and highlight metadata.
- WP-011 Document Viewer consumes persisted extraction data and highlight metadata.

## 3. Workflow Dependencies

- Review workspace features must not invoke extraction directly.
- All workflow APIs must read persisted extraction data as the authoritative source.
- Highlighting depends on preserved native metadata.
