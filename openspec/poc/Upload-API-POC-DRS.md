# Upload API POC DRS

## 1. Purpose

Define the POC-level contract for document upload validation.

## 2. Scope

- POST /api/v1/documents/upload
- upload PDF
- validate size
- validate type
- create document id
- persist to an in-memory repository for the POC
- return ingestion state only
- expose document status, current stage, and progress on the upload response

## 3. Behavioral Notes

- mock only
- no persistent storage
- no production queueing
- no production OCR invocation
- no extracted field summary on upload

## 4. Response Expectations

- return a document id
- return upload acceptance or validation failure
- return the current status, file metadata, and lifecycle progress
