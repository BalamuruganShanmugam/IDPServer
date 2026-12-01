# Bold IDP Server POC Module Catalog

## Purpose

Define the minimal server-side module set for validating the POC architecture and API contracts.

## Modules

| ID | Module | Purpose |
|---|---|---|
| P001 | Upload API | Accept document upload requests and return a document identifier |
| P002 | Processing Status API | Return document status, current stage, and progress information |
| P003 | OCR Processing API | Return mock OCR output for a document |
| P004 | Extraction API | Return mock extracted fields for a document |
| P005 | Dashboard API | Return aggregate POC dashboard metrics |
| P006 | Documents List API | Return seeded and uploaded document summaries |

## Scope Notes

- this catalog is intentionally limited to POC validation endpoints
- the modules are mock-first and do not imply production storage or production OCR logic
- all contracts should remain aligned to the POC vision and scope documents
