Implement document registration naming strategy.

Repository:
bold-idp-server

Requirements:

When a document is uploaded:

1. Check whether a document with the same original name already exists.

2. If not:

Return original file name.

Example:

Invoice.pdf

3. If exists:

Generate unique display name.

Examples:

Invoice.pdf
Invoice (2).pdf
Invoice (3).pdf

or

Invoice_001.pdf
Invoice_002.pdf

4. Store:

DocumentId

OriginalFileName

DisplayFileName

CreatedAt

CreatedBy

DocumentStatus

CurrentStage

Progress

5. Repository API must return DisplayFileName and lifecycle fields.

Endpoint:

GET /api/v1/documents

Response Example:

{
  "documentId": "DOC001",
  "originalFileName": "Invoice.pdf",
  "displayFileName": "Invoice (2).pdf",
  "documentStatus": "Uploaded",
  "currentStage": "Registered",
  "progress": 5
}

Use in-memory storage initially.

Do not use database yet.